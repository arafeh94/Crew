using Crew.Core.Git;

namespace Crew.Core.Tests;

/// <summary>Ctrl+click in a Rust file: what a name means where it is, in a small workspace on disk.</summary>
public sealed class RustLookupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crew-rust-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CodeLookup _lookup = new(new ProcessGitRunner());

    private const string Main = """
        mod db;
        mod error;

        use std::sync::Arc;
        use crate::db::{self, Store, StoreError as Failed};
        use crate::error::*;
        use helper::greet;

        pub struct App { store: Arc<Store>, name: String }

        impl App {
            pub fn new(name: &str) -> Self {
                Self { store: Arc::new(Store::new()), name: name.to_string() }
            }

            pub fn find(&self, id: u32) -> Result<db::Row, Failed> {
                let row = self.store.load(id)?;
                greet(&row.title);
                let title = String::new();
                Ok(row)
            }
        }

        fn main() {
            let app = App::new("x");
            let rows = db::all(&app);
            for name in rows.iter() { println!("{}", name.title); }
            match app.find(1) {
                Ok(found) => say!(found.title),
                Err(Failed::Missing { id }) => fail(id),
                Err(e) => drop(e),
            }
            let kind = db::Kind::Big;
        }
        """;

    private const string Db = """
        use crate::App;

        pub enum Kind { Small, Big }

        /// Not this: struct Row
        pub struct Row { pub title: String }

        pub enum StoreError { Missing { id: u32 }, Locked }

        #[derive(Default)]
        pub struct Store { rows: Vec<Row> }

        pub trait Load {
            fn load(&self, id: u32) -> Result<Row, StoreError>;
        }

        impl Store {
            pub const fn new() -> Self { Self { rows: Vec::new() } }
        }

        impl Load for Store {
            fn load(&self, id: u32) -> Result<Row, StoreError> { Err(StoreError::Missing { id }) }
        }

        pub(crate) fn all(app: &App) -> Vec<Row> { app.find(1).into_iter().collect() }
        """;

    public RustLookupTests()
    {
        Write("Cargo.toml", "[package]\nname = \"demo\"\n\n[workspace]\nmembers = [\"crates/helper\"]\n");
        Write("src/main.rs", Main);
        Write("src/db.rs", Db);
        Write("src/error.rs", "#[macro_export]\nmacro_rules! say { ($x:expr) => { fn hidden() {} }; }\n\npub fn fail(id: u32) {}\n");
        Write("crates/helper/Cargo.toml", "[package]\nname = \"helper\"\n");
        Write("crates/helper/src/lib.rs", "mod inner;\npub use inner::greet;\n");
        Write("crates/helper/src/inner.rs", "pub fn greet(who: &str) {}\npub struct New;\nimpl New { pub fn new() -> Self { New } }\n");
        new ProcessGitRunner().RunAsync(_root, ["init", "-q"], CancellationToken.None).GetAwaiter().GetResult(); // nothing added: a new project's files count too
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private void Write(string rel, string text)
    {
        var full = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    /// <summary>The line and column of ‸ in a piece of the file.</summary>
    private static (int Line, int Column) Spot(string text, string at)
    {
        text = text.Replace("\r\n", "\n");
        var plain = at.Replace("‸", "");
        var i = text.IndexOf(plain, StringComparison.Ordinal);
        Assert.True(i >= 0, plain);
        i += at.IndexOf('‸');
        return (text[..i].Count(c => c == '\n') + 1, i - (text[..i].LastIndexOf('\n') + 1) + 1);
    }

    private async Task<string> Go(string at, string file = "src/main.rs", string text = Main)
    {
        var (line, column) = Spot(text, at);
        return await _lookup.RustAsync(_root, "", file, text, line, column, CancellationToken.None) is { } h ? $"{h.Path}: {h.Text.Trim()}" : "nothing";
    }

    [Theory]
    [InlineData("App::‸new(\"x\")", "src/main.rs: pub fn new(name: &str) -> Self {")] // its own new, not Store's or New's
    [InlineData("Store::‸new()", "src/db.rs: pub const fn new() -> Self { Self { rows: Vec::new() } }")]
    [InlineData("self.‸store.load", "src/main.rs: pub struct App { store: Arc<Store>, name: String }")]
    [InlineData("self.store.‸load(id)", "src/db.rs: fn load(&self, id: u32) -> Result<Row, StoreError> { Err(StoreError::Missing { id }) }")] // through Arc, not the trait's
    [InlineData("&row.‸title", "src/db.rs: pub struct Row { pub title: String }")] // what load returns, past its ?
    [InlineData("name.‸title", "src/db.rs: pub struct Row { pub title: String }")] // one of what db::all returns
    [InlineData("app.‸find(1)", "src/main.rs: pub fn find(&self, id: u32) -> Result<db::Row, Failed> {")]
    [InlineData("db::‸all(&app)", "src/db.rs: pub(crate) fn all(app: &App) -> Vec<Row> { app.find(1).into_iter().collect() }")]
    [InlineData("db::Kind::‸Big", "src/db.rs: pub enum Kind { Small, Big }")]
    [InlineData("‸Failed> {", "src/db.rs: pub enum StoreError { Missing { id: u32 }, Locked }")] // as renamed by `use`
    [InlineData("‸greet(&row", "crates/helper/src/inner.rs: pub fn greet(who: &str) {}")] // another crate's, passed on by its lib.rs
    [InlineData("‸say!(found", "src/error.rs: macro_rules! say { ($x:expr) => { fn hidden() {} }; }")]
    [InlineData("‸fail(id)", "src/error.rs: pub fn fail(id: u32) {}")] // by use crate::error::*
    [InlineData("mod ‸db;", "src/db.rs: use crate::App;")] // the file it names
    [InlineData("{self, ‸Store,", "src/db.rs: pub struct Store { rows: Vec<Row> }")]
    public async Task A_name_opens_what_it_means_there(string at, string opens) => Assert.Equal(opens, await Go(at));

    [Theory]
    [InlineData("load(‸id)?", "src/main.rs: pub fn find(&self, id: u32) -> Result<db::Row, Failed> {")]
    [InlineData("name: ‸name.to", "src/main.rs: pub fn new(name: &str) -> Self {")]
    [InlineData("all(&‸app)", "src/main.rs: let app = App::new(\"x\");")]
    [InlineData("say!(‸found", "src/main.rs: Ok(found) => say!(found.title),")]
    [InlineData("‸name.title); }", "src/main.rs: for name in rows.iter() { println!(\"{}\", name.title); }")]
    [InlineData("drop(‸e)", "src/main.rs: Err(e) => drop(e),")]
    public async Task A_variable_is_its_own(string at, string opens) => Assert.Equal(opens, await Go(at));

    [Theory]
    [InlineData("String::‸new()")] // not the only String's: outside the repo
    [InlineData("name.‸to_string()")]
    [InlineData("rows.‸iter()")]
    [InlineData("use std::sync::‸Arc")]
    [InlineData("‸Ok(row)")]
    public async Task What_is_not_the_repo_s_opens_nothing(string at) => Assert.Equal("nothing", await Go(at));

    [Fact]
    public async Task Unsaved_edits_are_read_as_they_are_on_screen()
    {
        var edited = "fn fresh() {}\n" + Main.Replace("drop(e)", "fresh()");
        Assert.Equal("src/main.rs: fn fresh() {}", await Go("=> ‸fresh()", text: edited));
    }

    [Fact]
    public async Task Usages_are_only_those_that_mean_it()
    {
        async Task<IReadOnlyList<string>> Used(string at, string file, string text)
        {
            var (line, column) = Spot(text, at);
            return (await _lookup.RustUsagesAsync(_root, "", file, text, line, column, CancellationToken.None)).Select(h => $"{h.Path}: {h.Text.Trim()}").ToList();
        }
        Assert.Equal(["src/main.rs: let app = App::new(\"x\");"], await Used("pub fn ‸new(name", "src/main.rs", Main)); // no other type's new
        Assert.Equal(["src/main.rs: Self { store: Arc::new(Store::new()), name: name.to_string() }"], await Used("const fn ‸new", "src/db.rs", Db));
        Assert.Equal(["src/db.rs: pub(crate) fn all(app: &App) -> Vec<Row> { app.find(1).into_iter().collect() }", "src/main.rs: match app.find(1) {"],
            (await Used("pub fn ‸find", "src/main.rs", Main)).Order(StringComparer.Ordinal));
        Assert.Equal(["src/main.rs: let rows = db::all(&app);", "src/main.rs: match app.find(1) {"], await Used("let ‸app", "src/main.rs", Main));
    }

    [Fact]
    public void Comments_strings_and_raw_strings_are_blanked_lifetimes_are_not()
    {
        const string code = "let a = \"fn x() {\"; /* { /* } */ */ let c = '{'; let r = r#\"\"}\"#; fn f<'a>(s: &'a str) {} // }";
        var masked = RustCode.Mask(code);
        Assert.Equal(code.Length, masked.Length);
        Assert.Equal(1, masked.Count(c => c == '{'));
        Assert.Contains("fn f<'a>(s: &'a str) {}", masked);
        Assert.DoesNotContain("fn x", masked);
    }

    [Fact]
    public void A_file_s_items_know_their_owner()
    {
        var code = new RustCode("a.rs", "pub struct P<T> { pub(crate) map: HashMap<String, T>, n: u8 }\nimpl<T: Into<X>> From<Q> for P<T>\nwhere\n    T: Clone,\n{\n    type Out = u8;\n    fn from(q: Q) -> Self { fn inner() {} todo!() }\n}\nconst ALL: &[P] = &[P { n: 1 }];\nmod tests { #[test]\nasync fn works() {} }\n");
        Assert.Equal(
            ["struct P/", "field map/P", "field n/P", "type Out/P", "fn from/P", "fn inner/", "const ALL/", "mod tests/", "fn works/"],
            code.Items.OrderBy(i => i.Offset).Select(i => $"{i.Kind} {i.Name}/{i.Owner}"));
        Assert.Equal("From", code.Items.Single(i => i.Name == "from").Trait);
        Assert.Equal("HashMap<String, T>", code.Items.Single(i => i.Name == "map").Type);
        Assert.Equal(["tests"], code.Items.Single(i => i.Name == "works").Modules);
        Assert.True(code.HasTests);
    }
}
