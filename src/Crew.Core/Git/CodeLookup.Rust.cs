using System.Text.RegularExpressions;

namespace Crew.Core.Git;

/// <summary>
/// Ctrl+click in a Rust file. A name there says little by itself (every type has its own <c>new</c>), so it's read as
/// Rust reads it: a variable of the function first, a path by its modules and `use` lines, a method or a field on the
/// type of what's before the dot. A name from the standard library or another crate has nothing to open.
/// </summary>
public sealed partial class CodeLookup
{
    public static bool IsRust(string path) => path.EndsWith(".rs", StringComparison.OrdinalIgnoreCase);

    /// <summary>Where the name at a line and column (1-based) of a Rust file is defined; null when the repo doesn't define it.</summary>
    /// <param name="text">The file as it's on screen (its unsaved edits too).</param>
    public async Task<CodeHit?> RustAsync(string repoPath, string commit, string sourcePath, string text, int line, int column, CancellationToken ct)
    {
        var finder = new RustFinder(this, repoPath, commit, ct);
        var file = finder.Take(sourcePath, text);
        return (await finder.AtAsync(file, file.OffsetOf(line, column))).Hit;
    }

    /// <summary>
    /// Where the name defined at a line and column of a Rust file is used: the lines with the name, without those that
    /// mean something else (another type's method of the same name, a variable called the same).
    /// </summary>
    public async Task<IReadOnlyList<CodeHit>> RustUsagesAsync(string repoPath, string commit, string sourcePath, string text, int line, int column, CancellationToken ct)
    {
        var finder = new RustFinder(this, repoPath, commit, ct);
        var file = finder.Take(sourcePath, text);
        var name = file.WordAt(file.OffsetOf(line, column));
        if (!IsName(name)) return [];
        var target = (await finder.AtAsync(file, file.OffsetOf(line, column))).Hit ?? new CodeHit(sourcePath, line, file.Line(line));
        var folder = Folder(sourcePath);
        // A function's variable is used in this file only.
        var variable = (await finder.FileAsync(target.Path))?.Items.Any(i => i.Name == name && i.Line == target.Line) != true;
        var lines = await GrepAsync(repoPath, commit, ["-n", "-w", "-F", .. commit.Length == 0 ? new[] { "--untracked" } : [], "-e", name], [variable ? ":(literal)" + sourcePath : "*.rs"], ct);
        var found = new List<CodeHit>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var group in lines.GroupBy(l => l.Path)
                     .OrderByDescending(g => g.Key == sourcePath).ThenByDescending(g => Folder(g.Key) == folder).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            if (found.Count >= MaxUsages || found.Select(h => h.Path).Distinct().Count() >= MaxUsageFiles) break;
            if (group.Key != sourcePath && await finder.FileAsync(group.Key) is null) continue;
            var f = (await finder.FileAsync(group.Key))!;
            var here = new List<(CodeHit Hit, bool Import)>();
            foreach (Match m in Regex.Matches(f.Code, $@"(?<!\w){name}(?!\w)"))
            {
                var at = f.LineOf(m.Index);
                if (here.Any(h => h.Hit.Line == at) || (f.Path, at) == (target.Path, target.Line)) continue;
                if (f.Items.Any(i => i.Offset == m.Index)) continue; // another one's definition
                // Read what this one means while there's time; a big repo's rest is listed by name alone, unless every type has one so called.
                var (hit, known) = watch.Elapsed.TotalSeconds < 4 ? await finder.AtAsync(f, m.Index) : default;
                if (known || hit is not null ? !await finder.SameAsync(hit, target, name) : variable || RustFinder.IsUsual(name)) continue;
                here.Add((new CodeHit(f.Path, at, f.Line(at)), f.UseNames.Any(u => u.Offset == m.Index)));
            }
            // A `use` line says little when the file then uses the name.
            found.AddRange(here.Where(h => !h.Import || here.All(x => x.Import)).Select(h => h.Hit));
        }
        return found.Take(MaxUsages).ToList();
    }

    /// <summary>What a name means: where it's defined (null: not in the repo); <paramref name="Known"/>: that's sure, not only "couldn't tell".</summary>
    private readonly record struct RustFound(CodeHit? Hit, bool Known);

    /// <summary>One lookup's reading of the repo: its files, kept while it runs.</summary>
    private sealed partial class RustFinder(CodeLookup lookup, string repo, string commit, CancellationToken ct)
    {
        private const int MaxFiles = 80, MaxDepth = 12;

        /// <summary>A definition and its file.</summary>
        private sealed record Def(RustItem Item, RustCode File);

        /// <summary>A type as written, and the file (and the Self) it was written in.</summary>
        private sealed record Ty(string Text, RustCode File, string Self);

        /// <summary>A crate of the repo: its folder ("" the top) and the names it goes by.</summary>
        private sealed record Crate(string Folder, HashSet<string> Names);

        private readonly Dictionary<string, RustCode?> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<Def>> _defs = new(StringComparer.Ordinal);
        private readonly Dictionary<string, IReadOnlyList<RustCode>> _types = new(StringComparer.Ordinal);
        private IReadOnlyList<Crate>? _crates;
        private int _depth;

        public RustCode Take(string path, string text)
        {
            var file = new RustCode(path, text);
            _files[path] = file;
            return file;
        }

        public async Task<RustCode?> FileAsync(string path)
        {
            await ReadAsync([path]);
            return _files.GetValueOrDefault(path);
        }

        private async Task ReadAsync(IReadOnlyCollection<string> paths)
        {
            var missing = paths.Where(p => !_files.ContainsKey(p)).Distinct().ToList();
            if (missing.Count == 0) return;
            var texts = await lookup.TextsAsync(repo, commit, missing, ct);
            foreach (var p in missing) _files[p] = texts.TryGetValue(p, out var text) ? new RustCode(p, text) : null;
        }

        private Task<IReadOnlyList<CodeHit>> Grep(string pattern, params string[] paths) =>
            lookup.GrepAsync(repo, commit, ["-n", "-E", .. commit.Length == 0 ? new[] { "--untracked" } : [], "-e", pattern], paths, ct);

        // ---- What's at a place in a file -------------------------------------------------------------------------

        public async Task<RustFound> AtAsync(RustCode f, int offset)
        {
            var (from, to) = f.WordSpan(offset);
            var name = from < to ? f.Code[from..to] : "";
            if (!IsName(name) || Keywords.Contains(name)) return new(null, true);

            // A definition itself (`mod db;` is the file it names).
            if (f.Items.FirstOrDefault(i => i.Offset == from) is { } own) return await HitAsync(new Def(own, f));

            var before = f.Code[..from].TrimEnd();
            var after = f.Code[to..].TrimStart();
            var space = after.StartsWith("::", StringComparison.Ordinal) && !after.StartsWith("::<", StringComparison.Ordinal); // a module, a crate or a type then
            var call = after.StartsWith('(') || after.StartsWith("::<", StringComparison.Ordinal);
            if (before.EndsWith("r#", StringComparison.Ordinal)) before = before[..^2].TrimEnd();

            // Inside a `use` line: the path up to the name.
            if (f.UseNames.FirstOrDefault(u => u.Offset == from) is { Path: { } used }) return await PathAsync(f, from, used, false, imported: true);

            // A macro, by name: macros don't follow modules.
            if (after.StartsWith('!') && !after.StartsWith("!=", StringComparison.Ordinal))
            {
                var macros = (await DefsAsync(name)).Where(d => d.Item.Kind == "macro").ToList();
                return macros.Count > 0 ? await HitAsync(Nearest(macros, f)) : new(null, true);
            }

            if (before.EndsWith("::", StringComparison.Ordinal))
                return PathBefore(f, before.Length - 2) is { } quals ? await PathAsync(f, from, [.. quals, name], call, space: space) : new(null, false);

            if (before.EndsWith('.') && !before.EndsWith("..", StringComparison.Ordinal))
                return await OnValueAsync(f, before.Length - 1, name, call);

            if (name == "Self") return f.SelfAt(from) is { Length: > 0 } self ? await PathAsync(f, from, [self], false) : new(null, false);

            // `name: value` in a struct's literal or pattern is that struct's field.
            if (after.StartsWith(':') && !after.StartsWith("::", StringComparison.Ordinal) && LiteralAround(f, from) is { } type)
            {
                var path = type.Split("::", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                // An enum's variant has its own fields.
                if ((await FindAsync(f, from, path, false)).Def is { Item.Kind: "variant" } variant)
                    return variant.File.Items.FirstOrDefault(i => i.Offset > variant.Item.Offset && i.Kind == "field" && i.Name == name && i.Owner == variant.Item.Name) is { } its
                        ? await HitAsync(new Def(its, variant.File)) : new(null, true);
                if (await TypeDefAsync(new Ty(type, f, f.SelfAt(from)), from) is not { } literal) return new(null, false);
                return await MemberAsync(literal, name, call: false) is { } field ? await HitAsync(field) : new(null, true);
            }

            if (!char.IsUpper(name[0]) && RustScope.Find(f, from, name) is { } variable)
                return new(new CodeHit(f.Path, f.LineOf(variable.Offset), f.Line(f.LineOf(variable.Offset))), true);

            // A generic parameter of what's around it: <T: Read>.
            if (char.IsUpper(name[0]))
                foreach (var b in f.Blocks.Where(b => b.Kind.Length > 0 && b.Start <= from && from < b.Close).Reverse())
                    if (Regex.Match(f.Code[b.Start..b.Open], @"^[^<({]*<(?:[^{]*?,)?\s*(?:const\s+)?(" + name + @")\s*[:,>=]") is { Success: true } g
                        && Regex.IsMatch(f.Code[b.Start..(b.Start + g.Groups[1].Index)], @"^(?:[^<>]|->|<(?:[^<>]|->|<[^<>]*>)*>)*<(?:[^<>]|->|<(?:[^<>]|<[^<>]*>)*>)*$"))
                        return new(new CodeHit(f.Path, f.LineOf(b.Start + g.Groups[1].Index), f.Line(f.LineOf(b.Start + g.Groups[1].Index))), true);

            return await PathAsync(f, from, [name], call, space: space);
        }

        /// <summary>A definition as what to open: a `mod db;` is db.rs or db/mod.rs.</summary>
        private async Task<RustFound> HitAsync(Def d)
        {
            if (d.Item is { Kind: "mod", Body: false } && await ModFileAsync(d) is { } file) return new(new CodeHit(file.Path, 1, file.Line(1)), true);
            return new(new CodeHit(d.File.Path, d.Item.Line, d.File.Line(d.Item.Line)), true);
        }

        private async Task<RustCode?> ModFileAsync(Def mod)
        {
            var stem = Path.GetFileNameWithoutExtension(mod.File.Path);
            var folder = Folder(mod.File.Path);
            var root = stem is "mod" || await IsRootAsync(mod.File.Path) ? folder : Join(folder, stem);
            foreach (var m in mod.Item.Modules) root = Join(root, m);
            string[] paths = [Join(root, mod.Item.Name + ".rs"), Join(root, mod.Item.Name + "/mod.rs")];
            await ReadAsync(paths);
            return paths.Select(p => _files.GetValueOrDefault(p)).FirstOrDefault(x => x is not null);
        }

        private static string Join(string folder, string name) => folder.Length > 0 ? folder + "/" + name : name;

        /// <summary>Whether a usage's meaning is the definition looked for: itself, or the trait's own declaration of it.</summary>
        public async Task<bool> SameAsync(CodeHit? hit, CodeHit target, string name)
        {
            if (hit is null) return false;
            if (hit.Path == target.Path && hit.Line == target.Line) return true;
            Def? Of(CodeHit h, RustCode? f) => f?.Items.FirstOrDefault(i => i.Name == name && i.Line == h.Line) is { } i ? new Def(i, f) : null;
            var (a, b) = (Of(hit, await FileAsync(hit.Path)), Of(target, await FileAsync(target.Path)));
            return a is { Item.Trait.Length: > 0 } && a.Item.Trait == b?.Item.Trait && (a.Item.Owner == a.Item.Trait || b.Item.Owner == b.Item.Trait);
        }

        // ---- Definitions in the repo -----------------------------------------------------------------------------

        /// <summary>Everything the repo defines by a name with a word before it (fn, struct, mod …): not fields or variants.</summary>
        private async Task<IReadOnlyList<Def>> DefsAsync(string name)
        {
            if (_defs.TryGetValue(name, out var known)) return known;
            var hits = await Grep(@"(^|[^A-Za-z0-9_])(fn|struct|enum|union|trait|mod|type|const|static|macro_rules!)[[:space:]]+(mut[[:space:]]+)?(r#)?" + name + "([^A-Za-z0-9_]|$)", "*.rs");
            var paths = hits.Select(h => h.Path).Concat(_files.Keys).Distinct().ToList(); // the open file's unsaved ones too
            await ReadAsync(paths.Take(MaxFiles * 4).ToList());
            return _defs[name] = paths.Select(p => _files.GetValueOrDefault(p)).OfType<RustCode>()
                .SelectMany(f => f.Items.Where(i => i.Name == name && i.Kind is not ("field" or "variant")).Select(i => new Def(i, f))).ToList();
        }

        /// <summary>The files with a type's own definition or one of its impl blocks.</summary>
        private async Task<IReadOnlyList<RustCode>> TypeFilesAsync(string name)
        {
            if (_types.TryGetValue(name, out var known)) return known;
            var hits = await Grep(@"(^|[^A-Za-z0-9_])(impl|struct|enum|union|trait|type|for)([^A-Za-z0-9_].*)?[^A-Za-z0-9_]" + name + "([^A-Za-z0-9_]|$)", "*.rs");
            var paths = hits.Select(h => h.Path).Concat(_files.Keys).Distinct().Take(MaxFiles).ToList();
            await ReadAsync(paths);
            return _types[name] = paths.Select(p => _files.GetValueOrDefault(p)).OfType<RustCode>().ToList();
        }

        private static Def Nearest(IReadOnlyList<Def> defs, RustCode from) =>
            defs.OrderByDescending(d => d.File.Path == from.Path).ThenByDescending(d => Common(d.File.Path, from.Path)).ThenBy(d => d.File.Path.Length).ThenBy(d => d.Item.Line).First();

        /// <summary>How many folders two paths share from the top.</summary>
        private static int Common(string a, string b) => Folder(a).Split('/').Zip(Folder(b).Split('/')).TakeWhile(p => p.First == p.Second).Count();

        // ---- Crates and modules ----------------------------------------------------------------------------------

        [GeneratedRegex(@"name\s*=\s*""([^""]+)""")]
        private static partial Regex CrateName();

        private async Task<IReadOnlyList<Crate>> CratesAsync() => _crates ??= (await Grep(@"^[[:space:]]*name[[:space:]]*=[[:space:]]*""", "Cargo.toml", "**/Cargo.toml"))
            .GroupBy(h => Folder(h.Path))
            .Select(g => new Crate(g.Key, g.Select(h => CrateName().Match(h.Text).Groups[1].Value.Replace('-', '_')).ToHashSet(StringComparer.Ordinal)))
            .OrderByDescending(c => c.Folder.Length).ToList();

        private async Task<Crate> CrateOfAsync(string path) =>
            (await CratesAsync()).FirstOrDefault(c => c.Folder.Length == 0 || path.StartsWith(c.Folder + "/", StringComparison.Ordinal)) ?? new Crate("", []);

        private async Task<bool> IsRootAsync(string path) => (await ModuleAsync(path)).Count == 0;

        /// <summary>A file's module, from its crate's root: src/db/conn.rs is [db, conn]; lib.rs, main.rs, a test or a program of src/bin is the root.</summary>
        private async Task<IReadOnlyList<string>> ModuleAsync(string path)
        {
            var crate = await CrateOfAsync(path);
            var parts = (crate.Folder.Length > 0 ? path[(crate.Folder.Length + 1)..] : path)[..^3].Split('/').ToList();
            if (parts.Count == 1) return parts[0] is "build" or "main" or "lib" ? [] : parts;
            if (parts[0] is "src")
            {
                parts.RemoveAt(0);
                if (parts[0] is "bin" && parts.Count > 1) parts.RemoveRange(0, 2);
            }
            else if (parts[0] is "tests" or "examples" or "benches") parts.RemoveRange(0, 2);
            if (parts.Count > 0 && parts[^1] is "mod" || parts.Count == 1 && parts[0] is "lib" or "main") parts.RemoveAt(parts.Count - 1);
            return parts;
        }

        private async Task<IReadOnlyList<string>> ModuleOfAsync(Def d) => [.. await ModuleAsync(d.File.Path), .. d.Item.Modules];

        // ---- Paths: a::b::c --------------------------------------------------------------------------------------

        private async Task<RustFound> PathAsync(RustCode f, int offset, IReadOnlyList<string> path, bool call, bool imported = false, bool space = false)
        {
            var (def, known) = await FindAsync(f, offset, path, call, imported, space);
            if (def is not null) return await HitAsync(def);
            // A crate of the repo by its name: its lib.rs.
            if (path.Count == 1 && (await CratesAsync()).FirstOrDefault(c => c.Names.Contains(path[0])) is { } crate)
            {
                string[] roots = [Join(crate.Folder, "src/lib.rs"), Join(crate.Folder, "src/main.rs")];
                await ReadAsync(roots);
                if (roots.Select(r => _files.GetValueOrDefault(r)).FirstOrDefault(x => x is not null) is { } root) return new(new CodeHit(root.Path, 1, root.Line(1)), true);
            }
            return new(null, known);
        }

        /// <summary>
        /// What a path names, read in a file at an offset: through its `use` lines, then a type's member or a module's
        /// own. Known without a definition: it's from outside the repo.
        /// </summary>
        private async Task<(Def? Def, bool Known)> FindAsync(RustCode f, int offset, IReadOnlyList<string> path, bool call, bool imported = false, bool space = false, bool glob = false)
        {
            if (path.Count == 0 || ++_depth > MaxDepth) { _depth--; return (null, false); }
            try
            {
                var name = path[^1];
                if (path[0] == "Self" && f.SelfAt(offset) is { Length: > 0 } self) path = [self, .. path.Skip(1)];
                if (!imported && path[0] is not ("crate" or "self" or "super")
                    && f.Uses.FirstOrDefault(u => !u.Glob && u.Alias == path[0]) is { } use && (use.Path.Count > 1 || use.Path[0] != path[0]))
                {
                    var (at, sure) = await FindAsync(f, offset, [.. use.Path, .. path.Skip(1)], call, imported: true, space, glob);
                    if (at is not null || sure) return (at, sure);
                }

                if (path.Count > 1)
                {
                    // Type::member, an enum's variant, a trait's method.
                    if (char.IsUpper(path[^2][0]))
                    {
                        var (type, sure) = await FindAsync(f, offset, path.Take(path.Count - 1).ToList(), false, imported);
                        if (type is null) return (null, sure);
                        return (await MemberAsync(await FollowAsync(type), name, call), true);
                    }
                    return await InModuleAsync(f, offset, path, call, space, glob);
                }

                // On its own: this file's (the same inline module first), then what its globs bring in.
                var module = f.Blocks.Where(b => b.Kind == "mod" && b.Start <= offset && offset < b.Close).Select(b => b.Name).ToList();
                var here = f.Items.Where(i => i.Name == name && i.Owner.Length == 0 && Fits(i, call) && (!space || i.Kind is not ("fn" or "const" or "static")) && (!i.InFn || f.Around(i.Offset, "fn") is { } fn && fn.Open < offset && offset < fn.Close)).ToList();
                if (here.Count > 0) return (new Def(here.OrderByDescending(i => i.InFn).ThenByDescending(i => i.Modules.SequenceEqual(module)).ThenBy(i => i.Modules.Count).First(), f), true);
                foreach (var all in f.Uses.Where(u => u.Glob && u.Path.Count > 0 && u.Path[0] is not ("std" or "core" or "alloc")))
                {
                    if (all.Path is ["super"] && module.Count > 0) continue; // this file, read above
                    if ((await FindAsync(f, offset, [.. all.Path, name], call, imported: true, space, glob: true)).Def is { } through) return (through, true);
                }
                if (Prelude.Contains(name)) return (null, true);
                // Not brought in by anything read here (a macro's work): only when the repo has one by that name.
                var any = (await DefsAsync(name)).Where(d => d.Item is { Owner: "", InFn: false } && Fits(d.Item, call)).ToList();
                return any.Count == 1 && !space ? (any[0], true) : (null, false);
            }
            finally { _depth--; }
        }

        private static bool Fits(RustItem i, bool call) => i.Kind != "macro" && (!call || i.Kind is "fn" or "struct" or "type" or "variant");

        /// <summary>module::name: the module worked out from crate, self, super, a crate's name or a module here; an outside crate's is known not to be here.</summary>
        private async Task<(Def? Def, bool Known)> InModuleAsync(RustCode f, int offset, IReadOnlyList<string> path, bool call, bool space, bool glob)
        {
            var crate = await CrateOfAsync(f.Path);
            var inline = f.Blocks.Where(b => b.Kind == "mod" && b.Start <= offset && offset < b.Close).Select(b => b.Name).ToList();
            List<string> at = [.. await ModuleAsync(f.Path), .. inline];
            var segments = path.Take(path.Count - 1).ToList();
            var name = path[^1];
            switch (segments[0])
            {
                case "crate": at = []; segments.RemoveAt(0); break;
                case "self": segments.RemoveAt(0); break;
                case "super":
                    while (segments.Count > 0 && segments[0] == "super")
                    {
                        if (at.Count > 0) at.RemoveAt(at.Count - 1);
                        segments.RemoveAt(0);
                    }
                    break;
                default:
                    if (f.Items.Any(i => i.Kind == "mod" && i.Name == segments[0])) break;
                    if ((await CratesAsync()).FirstOrDefault(c => c.Names.Contains(segments[0])) is { } other) { (crate, at) = (other, []); segments.RemoveAt(0); break; }
                    // An older crate's paths start at its root; anything else is a crate from outside.
                    var modules = await DefsAsync(segments[0]);
                    var root = false;
                    foreach (var m in modules.Where(d => d.Item.Kind == "mod"))
                        if ((await CrateOfAsync(m.File.Path)).Folder == crate.Folder && (await ModuleOfAsync(m)).Count == 0) root = true;
                    if (!root) return (null, true);
                    at = [];
                    break;
            }
            at.AddRange(segments);

            var best = new List<(Def Def, int Score)>();
            foreach (var d in (await DefsAsync(name)).Where(d => d.Item is { Owner: "", InFn: false } && Fits(d.Item, call) && (!space || d.Item.Kind is not ("fn" or "const" or "static"))))
            {
                if ((await CrateOfAsync(d.File.Path)).Folder != crate.Folder) continue;
                var module = await ModuleOfAsync(d);
                best.Add((d, module.SequenceEqual(at) ? 3 : module.Take(at.Count).SequenceEqual(at) ? 2 : 1));
            }
            var exact = best.Where(b => b.Score == 3).Select(b => b.Def).ToList();
            if (exact.Count > 0) return (Nearest(exact, f), true);

            // Not defined there: the module passes it on (`pub use inner::Name`).
            foreach (var file in await ModuleFilesAsync(crate, at))
                foreach (var use in file.Uses.Where(u => u.Path.Count > 0 && (u.Glob || u.Alias == name)))
                    if (!(file == f && use.Glob && use.Path.SequenceEqual(path.Take(path.Count - 1)))
                        && (await FindAsync(file, 0, use.Glob ? [.. use.Path, name] : use.Path, call, imported: true, space, glob)).Def is { } passed) return (passed, true);
            if (glob) best.RemoveAll(b => b.Score < 3); // one of many places it may come from: only when it's really there
            return best.Count > 0 ? (best.OrderByDescending(b => b.Score).ThenByDescending(b => Common(b.Def.File.Path, f.Path)).First().Def, true) : (null, true);
        }

        /// <summary>The file or files a crate's module is written in (its root: lib.rs and main.rs).</summary>
        private async Task<IReadOnlyList<RustCode>> ModuleFilesAsync(Crate crate, IReadOnlyList<string> module)
        {
            var src = Join(crate.Folder, "src");
            var stem = string.Join('/', module.Prepend(src));
            string[] paths = module.Count == 0 ? [src + "/lib.rs", src + "/main.rs"] : [stem + ".rs", stem + "/mod.rs"];
            await ReadAsync(paths);
            return paths.Select(p => _files.GetValueOrDefault(p)).OfType<RustCode>().ToList();
        }

        /// <summary>The names before a :: that ends at <paramref name="end"/> (Vec::&lt;u8&gt;:: is [Vec]); null for &lt;T as X&gt;::.</summary>
        private static List<string>? PathBefore(RustCode f, int end)
        {
            var path = new List<string>();
            var i = end;
            while (true)
            {
                while (i > 0 && char.IsWhiteSpace(f.Code[i - 1])) i--;
                if (i > 0 && f.Code[i - 1] == '>')
                {
                    i = f.Opening(i - 1);
                    if (i <= 0) return null;
                    while (i > 0 && (char.IsWhiteSpace(f.Code[i - 1]) || f.Code[i - 1] == ':')) i--;
                }
                var to = i;
                while (i > 0 && RustCode.IsWord(f.Code[i - 1])) i--;
                if (i == to) return path.Count > 0 ? path : null;
                path.Insert(0, f.Code[i..to]);
                var j = i;
                while (j > 0 && char.IsWhiteSpace(f.Code[j - 1])) j--;
                if (j < 2 || f.Code[j - 1] != ':' || f.Code[j - 2] != ':') return path;
                i = j - 2;
            }
        }

        // ---- A type's members ------------------------------------------------------------------------------------

        /// <summary>A type alias's own type, when the repo defines it.</summary>
        private async Task<Def> FollowAsync(Def d) =>
            d.Item is { Kind: "type", Type.Length: > 0 } && await TypeDefAsync(new Ty(d.Item.Type, d.File, d.Item.Owner), d.Item.Offset) is { } real ? real : d;

        /// <summary>A type's method, field, variant or const; else its trait's, when the type leaves it as the trait has it.</summary>
        private async Task<Def?> MemberAsync(Def type, string name, bool call)
        {
            var files = await TypeFilesAsync(type.Item.Name);
            var all = files.OrderByDescending(f => f.Path == type.File.Path).ThenByDescending(f => Common(f.Path, type.File.Path))
                .SelectMany(f => f.Items.Where(i => i.Name == name && i.Owner == type.Item.Name).Select(i => new Def(i, f))).ToList();
            if (all.Count > 0)
                return all.FirstOrDefault(d => (d.Item.Kind == "fn") == call && d.Item.Trait.Length == 0) ?? all.FirstOrDefault(d => (d.Item.Kind == "fn") == call) ?? all[0];
            var traits = files.SelectMany(f => f.Blocks).Where(b => b.Kind == "impl" && b.Name == type.Item.Name && b.Trait.Length > 0).Select(b => b.Trait).ToHashSet(StringComparer.Ordinal);
            var declared = (await DefsAsync(name)).Where(d => d.Item.Owner.Length > 0 && d.Item.Owner == d.Item.Trait).ToList();
            var own = declared.Where(d => traits.Contains(d.Item.Trait)).ToList();
            return own.Count > 0 ? Nearest(own, type.File) : null;
        }

        /// <summary>.name on a value: the member of its type; when the type can't be told, the one the name and what it's called on point to.</summary>
        private async Task<RustFound> OnValueAsync(RustCode f, int dot, string name, bool call)
        {
            var (type, outside) = await ValueAsync(f, dot);
            if (type is not null) return await MemberAsync(type, name, call) is { } member ? await HitAsync(member) : new(null, true);
            // A type from outside can still have a method from a trait of the repo.
            var defs = (await DefsAsync(name)).Where(d => d.Item.Kind == "fn" && d.Item.Owner.Length > 0).ToList();
            var traits = defs.Where(d => d.Item.Owner == d.Item.Trait).ToList();
            if (outside) return call && traits.Count == 1 && !Usual.Contains(name) ? await HitAsync(traits[0]) : new(null, true);
            if (Usual.Contains(name)) return new(null, false);
            if (!call)
            {
                var fields = new List<Def>();
                foreach (var file in (await Grep(@"(^|[^A-Za-z0-9_.])" + name + "[[:space:]]*:([^:]|$)", "*.rs")).Select(h => h.Path).Distinct().Take(MaxFiles))
                    if (await FileAsync(file) is { } x) fields.AddRange(x.Items.Where(i => i.Name == name && i.Kind == "field").Select(i => new Def(i, x)));
                return fields.Count == 1 ? new((await HitAsync(fields[0])).Hit, false) : new(null, false);
            }
            if (defs.Count == 0) return new(null, true);
            var on = Receiver(f.Code[..(dot + 1)]) ?? "";
            var pick = defs.Count == 1 ? defs[0]
                : defs.FirstOrDefault(d => Alike(on, d.Item.Owner)) ?? traits.FirstOrDefault() ?? Nearest(defs, f);
            return new((await HitAsync(pick)).Hit, false);
        }

        // ---- What type a value is --------------------------------------------------------------------------------

        /// <summary>The repo's type of the value that ends before <paramref name="end"/>; Outside: it's a type from another crate.</summary>
        private async Task<(Def? Type, bool Outside)> ValueAsync(RustCode f, int end)
        {
            if (await TypeOfAsync(f, end) is not { } type) return (null, false);
            var bare = Bare(type.Text);
            if (Args(bare) is null && bare.Length == 1) return (null, false); // a generic's T: its bounds aren't read
            return await TypeDefAsync(type, 0) is { } def ? (def, false) : (null, true);
        }

        /// <summary>Where a type as written is defined (through &amp;, Arc, Box …); null when it isn't the repo's.</summary>
        private async Task<Def?> TypeDefAsync(Ty type, int offset)
        {
            var bare = Regex.Replace(Bare(type.Text), @"<[\s\S]*$", "").Trim();
            var path = bare.Split("::", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
            if (path.Count == 0 || path.Any(p => !IsName(p))) return null;
            if (path[0] == "Self")
            {
                if (type.Self.Length == 0) return null;
                path[0] = type.Self;
            }
            var def = (await FindAsync(type.File, offset, path, false)).Def;
            return def?.Item.Kind switch
            {
                "struct" or "enum" or "union" or "trait" => def,
                "type" when def.Item.Type.Length > 0 => await FollowAsync(def) is var real && real != def ? real : null,
                _ => null,
            };
        }

        /// <summary>The type of the expression that ends at <paramref name="end"/>, followed from its start: self.repo.find(id)?</summary>
        private async Task<Ty?> TypeOfAsync(RustCode f, int end)
        {
            if (++_depth > MaxDepth) { _depth--; return null; }
            try
            {
                var start = ChainStart(f, end);
                return start < 0 ? null : await EvalAsync(f, start, end);
            }
            finally { _depth--; }
        }

        /// <summary>Where the chain of names, calls and dots that ends at <paramref name="end"/> starts (-1: it can't be followed).</summary>
        private static int ChainStart(RustCode f, int end)
        {
            var code = f.Code;
            var i = end;
            while (true)
            {
                while (i > 0 && (char.IsWhiteSpace(code[i - 1]) || code[i - 1] == '?')) i--;
                if (i == 0) return -1;
                while (i > 0 && code[i - 1] is ')' or ']')
                {
                    i = f.Opening(i - 1);
                    if (i < 0) return -1;
                    while (i > 0 && (code[i - 1] == '?' || char.IsWhiteSpace(code[i - 1]) && i > 1 && code[i - 2] is ')' or ']' or '?')) i--;
                }
                if (i > 0 && code[i - 1] == '>') // a call's ::<T>
                {
                    i = f.Opening(i - 1);
                    if (i < 2 || code[i - 1] != ':') return -1;
                    i -= 2;
                }
                var to = i;
                while (i > 0 && RustCode.IsWord(code[i - 1])) i--;
                if (i == to) return code[i] == '(' ? i : -1;
                var j = i;
                while (j > 0 && char.IsWhiteSpace(code[j - 1])) j--;
                if (j > 1 && code[j - 1] == '.' && code[j - 2] != '.') { i = j - 1; continue; }
                if (j > 1 && code[j - 1] == ':' && code[j - 2] == ':') { i = j - 2; continue; }
                return i;
            }
        }

        /// <summary>A chain's type, name by name from its start.</summary>
        private async Task<Ty?> EvalAsync(RustCode f, int start, int end)
        {
            var code = f.Code;
            var i = start;
            void Space() { while (i < end && char.IsWhiteSpace(code[i])) i++; }
            string Word() { var from = i; while (i < end && RustCode.IsWord(code[i])) i++; return code[from..i]; }

            Ty? type;
            if (code[i] == '(')
            {
                var close = f.Closing(i);
                type = close < end ? await TypeOfAsync(f, close) : null;
                i = close + 1;
            }
            else
            {
                var path = new List<string>();
                while (true)
                {
                    if (i < end && code[i] == '<') { i = f.Closing(i) + 1; Space(); if (i + 1 < end && code[i] == ':') { i += 2; Space(); } else break; }
                    if (Word() is not { Length: > 0 } word) return null;
                    path.Add(word);
                    Space();
                    if (i + 1 < end && code[i] == ':' && code[i + 1] == ':') { i += 2; Space(); if (i < end && code[i] == '<') continue; }
                    else break;
                }
                if (Keywords.Contains(path[0]) && path[0] is not ("self" or "Self" or "crate" or "super")) return null;
                var called = i < end && code[i] == '(';
                if (called) i = f.Closing(i) + 1;
                type = await NamedAsync(f, start, path, called);
            }

            while (type is not null)
            {
                Space();
                if (i >= end) return type;
                if (code[i] == '?') { type = Inner(type, "Option", "Result"); i++; continue; }
                if (code[i] == '[') { i = f.Closing(i) + 1; type = Element(type) ?? await OutsideAsync(type); continue; }
                if (code[i] != '.') return null;
                i++;
                Space();
                if (Word() is not { Length: > 0 } name) return null;
                if (name == "await") continue;
                Space();
                if (i + 2 < end && code[i] == ':' && code[i + 1] == ':') { i = f.Closing(i + 2) + 1; Space(); }
                var called = i < end && code[i] == '(';
                if (called) i = f.Closing(i) + 1;
                var on = await TypeDefAsync(type, 0);
                var member = on is null ? null : await MemberAsync(on, name, called);
                type = member is not null ? OfDef(member) : !called ? null
                    : AfterStd(type, name) ?? (on is not null || name is "map" or "and_then" or "map_or" or "map_or_else" or "collect" or "fold" or "then" or "flatten" ? null : await OutsideAsync(type));
            }
            return null;
        }

        /// <summary>What another crate's type hands on (a Json value's part, a String's trim): not the repo's, whatever it is.</summary>
        private async Task<Ty?> OutsideAsync(Ty type) =>
            Bare(type.Text) is { Length: > 1 } && await TypeDefAsync(type, 0) is null ? type with { Text = "OutsideTheRepo" } : null;

        /// <summary>What a chain's first name is: self, a variable, a function's result, a type made with Name(…) or Name::new().</summary>
        private async Task<Ty?> NamedAsync(RustCode f, int offset, List<string> path, bool called)
        {
            var self = f.SelfAt(offset);
            if (path is ["self"]) return self.Length > 0 ? new Ty(self, f, self) : null;
            if (path.Count == 1 && !called && !char.IsUpper(path[0][0]) && RustScope.Find(f, offset, path[0]) is { } variable) return await VariableAsync(f, variable);
            var (def, _) = await FindAsync(f, offset, path, called);
            if (def is not null) return OfDef(def);
            // A type from outside: Arc::new(x) is what x is; HashMap::new() stays HashMap.
            return path.Count > 1 && char.IsUpper(path[^2][0]) ? new Ty(path[^2], f, self) : null;
        }

        private static Ty? OfDef(Def d)
        {
            var i = d.Item;
            var self = i.Owner.Length > 0 ? i.Owner : "";
            return i.Kind switch
            {
                "fn" or "field" or "const" or "static" => i.Type.Length > 0 ? new Ty(i.Type, d.File, self) : null,
                "variant" => new Ty(i.Owner, d.File, i.Owner),
                "struct" or "enum" or "union" or "type" => new Ty(i.Name, d.File, i.Name),
                _ => null,
            };
        }

        /// <summary>A variable's type: as it's declared, or its value's.</summary>
        private async Task<Ty?> VariableAsync(RustCode f, RustScope.Variable v)
        {
            var self = f.SelfAt(v.Offset);
            Ty? type = null;
            if (v.Type.Length > 0) type = new Ty(v.Type, f, self);
            else if (v.ValueStart >= 0)
            {
                var (from, to) = (v.ValueStart, v.ValueEnd);
                while (from < to && (char.IsWhiteSpace(f.Code[from]) || f.Code[from] is '&' or '*')) from++;
                if (Regex.Match(f.Code[from..to], @"^mut\s+") is { Success: true } mut) from += mut.Length;
                while (to > from && char.IsWhiteSpace(f.Code[to - 1])) to--;
                if (Regex.Match(f.Code[from..to], @"^((?:\w+\s*::\s*)*[A-Z]\w*)\s*(?:::\s*<[^{}]*>\s*)?\{") is { Success: true } literal) type = new Ty(literal.Groups[1].Value, f, self);
                else if (Regex.Match(f.Code[from..to], @"^(?:Arc|Rc|Box|Mutex|RwLock|RefCell|Some|Ok)(?:::new)?\s*\(") is { Success: true } wrap && f.Closing(from + wrap.Length - 1) == to - 1)
                    type = await VariableAsync(f, v with { ValueStart = from + wrap.Length, ValueEnd = to - 1, Unwrap = false, Each = false });
                else if (from < to && f.Code[to - 1] != '}' && ChainStart(f, to) == from) type = await TypeOfAsync(f, to);
            }
            else if (v.On >= 0 && await TypeOfAsync(f, v.On) is { } on) type = Element(on) ?? (Inner(on, "Option", "Result") is var held && held != on ? held : null);
            if (type is not null && v.Unwrap && v.Type.Length > 0 && Args(Bare(type.Text)) is { Count: > 0 } wrapped) return type with { Text = wrapped[0] }; // Parameters(a): Parameters<Args>
            if (type is not null && v.Unwrap) type = Inner(type, "Option", "Result");
            if (type is not null && v.Each) type = Element(type);
            return type;
        }

        // ---- Types as written ------------------------------------------------------------------------------------

        /// <summary>A type without what a dot sees through: &amp;, mut, lifetimes, dyn, impl, Arc, Box, a lock's guard …</summary>
        private static string Bare(string type)
        {
            while (true)
            {
                var t = Regex.Replace(type.Trim(), @"^(?:&\s*|'\w+\s+|mut\s+|dyn\s+|impl\s+|\*\s*(?:const|mut)\s+)+", "").Trim();
                t = Regex.Replace(t, @"\s*\+\s*(?:'\w+|Send|Sync|Unpin|\?Sized)\b", "").Trim();
                if (t.StartsWith('(') && t.EndsWith(')') && !t.Contains(',')) t = t[1..^1].Trim();
                if (Args(t) is { } args && Wrappers.Contains(Head(t))) t = args.FirstOrDefault(a => !a.StartsWith('\'')) ?? "";
                if (t == type) return t;
                type = t;
            }
        }

        /// <summary>The last name of a type's path, without its arguments: std::sync::Arc&lt;T&gt; is Arc.</summary>
        private static string Head(string type) => Regex.Match(type, @"^(?:\w+\s*::\s*)*(\w+)").Groups[1].Value;

        /// <summary>A generic type's arguments (null: it has none).</summary>
        private static List<string>? Args(string type)
        {
            var open = type.IndexOf('<');
            if (open < 0 || !type.EndsWith('>')) return null;
            var args = new List<string>();
            var (depth, from) = (0, open + 1);
            for (var i = from; i < type.Length - 1; i++)
            {
                if (type[i] is '<' or '(' or '[') depth++;
                else if (type[i] is '>' or ')' or ']' && type[i - 1] is not ('-' or '=')) depth--;
                else if (type[i] == ',' && depth == 0) { args.Add(type[from..i].Trim()); from = i + 1; }
            }
            args.Add(type[from..^1].Trim());
            return args.Where(a => a.Length > 0).ToList();
        }

        /// <summary>What a wrapper of one of these names holds; any other type as it is.</summary>
        private static Ty Inner(Ty type, params string[] wrappers) =>
            Bare(type.Text) is var t && Args(t) is { Count: > 0 } args && (wrappers.Contains(Head(t)) || Head(t) == "Result") ? type with { Text = args[0] } : type;

        /// <summary>What a list holds (null when it can't be told).</summary>
        private static Ty? Element(Ty type)
        {
            var t = Bare(type.Text);
            if (t.StartsWith('[') && t.EndsWith(']')) return type with { Text = t[1..^1].Split(';')[0].Trim() };
            if (Regex.Match(t, @"Item\s*=\s*([\s\S]+?)>?$") is { Success: true } item) return type with { Text = item.Groups[1].Value };
            return Head(t) is "Vec" or "VecDeque" or "HashSet" or "BTreeSet" or "Option" or "BinaryHeap" or "IndexSet" && Args(t) is { Count: > 0 } args ? type with { Text = args[0] } : null;
        }

        /// <summary>A standard method's result, for the ones that hand on what they're called on or what it holds.</summary>
        private static Ty? AfterStd(Ty type, string method)
        {
            switch (method)
            {
                case "unwrap" or "expect" or "unwrap_or_default" or "unwrap_or" or "unwrap_or_else":
                    return Inner(type, "Option");
                case "clone" or "as_ref" or "as_mut" or "as_deref" or "as_deref_mut" or "to_owned" or "cloned" or "copied" or "ok" or "ok_or" or "ok_or_else" or "map_err"
                    or "context" or "with_context" or "iter" or "iter_mut" or "into_iter" or "rev" or "filter" or "skip" or "take" or "take_while" or "to_vec" or "into_inner" or "as_slice":
                    return type;
                case "lock" or "read" or "write" or "borrow" or "borrow_mut" or "get_mut" or "blocking_lock":
                    var t = Bare(type.Text);
                    return Head(t) is "Mutex" or "RwLock" or "RefCell" or "OnceCell" or "OnceLock" && Args(t) is { Count: > 0 } held ? type with { Text = held[0] }
                        : method == "get_mut" ? AfterStd(type, "get") : type;
                case "get" or "first" or "last" or "next" or "pop" or "find" or "first_mut" or "last_mut" or "remove" or "nth":
                    var list = Bare(type.Text);
                    return Head(list) is "HashMap" or "BTreeMap" or "IndexMap" or "DashMap" && Args(list) is { Count: > 1 } kv ? type with { Text = kv[1] } : Element(type);
                default:
                    return null;
            }
        }

        /// <summary>The struct whose { } a `name:` is directly in: a literal's or a pattern's (null: it isn't in one).</summary>
        private static string? LiteralAround(RustCode f, int offset)
        {
            var depth = 0;
            for (var i = offset - 1; i >= 0; i--)
            {
                var c = f.Code[i];
                if (c is ')' or ']' or '}') depth++;
                else if (c is '(' or '[' && depth-- == 0) return null;
                else if (c == ';' && depth == 0) return null;
                else if (c == '{' && depth-- == 0)
                    return Regex.Match(f.Code[Math.Max(0, i - 200)..i], @"((?:\w+\s*::\s*)*[A-Z]\w*)\s*(?:::\s*<[^<>]*>\s*)?$") is { Success: true } m
                        && !Regex.IsMatch(f.Code[Math.Max(0, i - 200)..i], @"(->|\bfor|\bimpl|\btrait|\bstruct|\benum)\s[^;{}]*$") ? m.Groups[1].Value : null;
            }
            return null;
        }

        private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
        {
            "Arc", "Rc", "Box", "Cow", "Pin", "Ref", "RefMut", "MutexGuard", "RwLockReadGuard", "RwLockWriteGuard", "OwnedMutexGuard", "ManuallyDrop", "LazyLock", "Lazy",
        };

        private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
        {
            "as", "async", "await", "break", "const", "continue", "crate", "dyn", "else", "enum", "extern", "false", "fn", "for", "if", "impl", "in", "let", "loop", "match", "mod",
            "move", "mut", "pub", "ref", "return", "self", "static", "struct", "super", "trait", "true", "type", "unsafe", "use", "where", "while", "yield",
        };

        /// <summary>Names every Rust file has without a `use`: never guessed to be the repo's.</summary>
        private static readonly HashSet<string> Prelude = new(StringComparer.Ordinal)
        {
            "Option", "Some", "None", "Result", "Ok", "Err", "String", "Vec", "Box", "ToString", "ToOwned", "Clone", "Copy", "Send", "Sync", "Sized", "Drop", "Fn", "FnMut", "FnOnce",
            "Iterator", "IntoIterator", "Extend", "DoubleEndedIterator", "ExactSizeIterator", "Default", "From", "Into", "TryFrom", "TryInto", "FromIterator", "AsRef", "AsMut", "PartialEq",
            "Eq", "PartialOrd", "Ord", "Debug", "Hash", "drop", "str", "bool", "char", "usize", "isize", "u8", "u16", "u32", "u64", "u128", "i8", "i16", "i32", "i64", "i128", "f32", "f64",
        };

        public static bool IsUsual(string name) => Usual.Contains(name);

        /// <summary>Methods most types have: with the type unknown, one of these is never guessed.</summary>
        private static readonly HashSet<string> Usual = new(StringComparer.Ordinal)
        {
            "new", "clone", "fmt", "eq", "ne", "cmp", "partial_cmp", "hash", "default", "from", "into", "try_from", "try_into", "as_ref", "as_mut", "borrow", "deref", "drop", "next", "iter",
            "iter_mut", "into_iter", "len", "is_empty", "get", "get_mut", "insert", "remove", "push", "pop", "extend", "contains", "contains_key", "map", "and_then", "filter", "collect",
            "unwrap", "expect", "unwrap_or", "ok", "err", "to_string", "to_owned", "as_str", "as_bytes", "to_vec", "write", "read", "flush", "lock", "send", "recv", "join", "split", "trim", "parse", "execute",
            "find", "take", "replace", "clear", "first", "last", "min", "max", "sum", "count", "any", "all", "fold", "zip", "chain", "rev", "skip", "poll", "source", "serialize", "deserialize",
        };
    }
}
