using System.Text.Json;
using Crew.Core.Ai;
using Crew.Core.Previews;

namespace Crew.Core.Tests;

public sealed class PreviewTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("crew-preview-").FullName;

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private void Put(string rel, string text)
    {
        var full = Path.Combine(_repo, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private void Project(string at = "")
    {
        Put(at + "package.json", """{"dependencies":{"react":"19"},"devDependencies":{"vite":"8"}}""");
        Put(at + "node_modules/vite/package.json", "{}");
    }

    [Theory]
    [InlineData("export function Form() {}", "Form")]
    [InlineData("export default function Page() {}", "Page")]
    [InlineData("export const Card = memo(() => null);", "Card")]
    [InlineData("function Row() {}\nexport { Row, type RowProps };", "Row")]
    [InlineData("export default () => null;", "default")]
    [InlineData("const App = () => null;\nexport default App;", "default")]
    [InlineData("export const MAX_ROWS = 3;\nexport const useRows = () => 1;", "")]
    [InlineData("export const FormContext = createContext<X | null>(null);", "")]
    [InlineData("export type Props = {};\nexport interface Other {}", "")]
    public void Finds_what_a_file_exports_that_draws(string code, string expected) =>
        Assert.Equal(expected, string.Join(",", PreviewProject.ComponentsOf(code)));

    [Fact]
    public void Finds_the_nearest_vite_project_in_a_repository()
    {
        Project("web/");
        Put("web/src/Form.tsx", "export function Form() {}");
        var (p, why) = PreviewProject.Find(_repo, "web/src/Form.tsx");
        Assert.Null(why);
        Assert.Equal(("src/Form.tsx", "web/"), (p!.File, p.Prefix));
        Assert.Equal(Path.Combine(_repo, "web"), p.Root);
    }

    [Fact]
    public void Says_why_there_is_no_preview()
    {
        Put("src/Form.tsx", "export function Form() {}");
        Assert.Contains("built with Vite", PreviewProject.Find(_repo, "src/Form.tsx").Why);
        Put("package.json", """{"dependencies":{"react":"19","vite":"8"}}""");
        Assert.Contains("npm install", PreviewProject.Find(_repo, "src/Form.tsx").Why);
        Put("src/rows.tsx", "export const useRows = () => 1;");
        Assert.Contains("no component", PreviewProject.Find(_repo, "src/rows.tsx").Why);
        Assert.Contains("isn't in the folder", PreviewProject.Find(_repo, "../Form.tsx").Why);
    }

    [Fact]
    public void An_example_is_kept_outside_the_repository()
    {
        Project();
        Put("src/Form.tsx", "export function Form() {}");
        var kept = Path.Combine(_repo, "kept");
        var examples = new PreviewExamples(kept);
        var p = PreviewProject.Find(_repo, "src/Form.tsx").Project!;
        Assert.Null(examples.Read(p));
        examples.Save(p, "export const states = {};\n");
        Assert.Equal("export const states = {};\n", examples.Read(p));
        Assert.StartsWith(kept, examples.PathOf(p));
        Assert.EndsWith(Path.Combine("src", "Form.tsx.example.tsx"), examples.PathOf(p));
        Assert.NotEqual(examples.FolderOf(@"C:\a\web"), examples.FolderOf(@"C:\b\web"));
    }

    [Fact]
    public void The_prompt_has_the_component_its_test_imports_entry_and_where_its_colours_are()
    {
        Project();
        Put("index.html", """<html><body><script type="module" src="/src/main.tsx"></script></body></html>""");
        Put("src/main.tsx", "// THE ENTRY");
        Put("src/types.ts", "// THE TYPES");
        Put("src/lib/api.ts", "// THE API");
        Put("src/Form.test.tsx", "// THE TEST");
        Put("src/theme.css", ":root { --page: 1 }\n@layer base { .training, .school { --card: #fff; } }");
        Put("src/Form.tsx", "import type { A } from './types';\nimport { api } from '@/lib/api';\nimport { x } from 'react';\nexport function Form() { return <div className=\"bg-[var(--card)] m-[var(--page)]\" />; }");
        var p = PreviewProject.Find(_repo, "src/Form.tsx").Project!;
        var prompt = PreviewPrompt.Build(p);
        foreach (var part in new[] { "THE ENTRY", "THE TYPES", "THE API", "THE TEST", "bg-[var(--card)]" }) Assert.Contains(part, prompt);
        Assert.Equal([".school", ".training"], PreviewPrompt.VariableScopes(_repo, File.ReadAllText(p.FullPath)).Order());
        Assert.Contains("a long title", PreviewPrompt.Build(p, "export const states = {}", add: "a long title"));
        Assert.Contains("it draws nothing", PreviewPrompt.Build(p, "export const states = {}", failed: ("Sent", "it draws nothing")));
    }

    [Fact]
    public void An_answer_is_a_module_with_states()
    {
        static AskResult Of(object code) => new(null, JsonSerializer.SerializeToElement(new { code }), null, null, null, 0);
        Assert.True(PreviewPrompt.TryParse(Of("```tsx\nimport { Form } from './Form';\nexport const states = {};\n```"), out var code));
        Assert.StartsWith("import", code);
        Assert.False(PreviewPrompt.TryParse(Of("export const other = 1;"), out _));
        Assert.True(PreviewPrompt.TryParse(new("export const states = {};", null, null, null, null, 0), out _));
    }

    [Fact]
    public void Reads_the_names_of_the_states()
    {
        const string code = """
            const data = { label: () => 1 };
            export const states = {
              "Filled in": () => <Form a={{ inner: () => 1 }} />,
              Sent: () => {
                return <Form
                  onSend={{
                    done: () => 1 }} />;
              },
            };
            export const responses = {
              path: () => 1,
            };
            """;
        Assert.Equal(["Filled in", "Sent"], PreviewPrompt.StatesOf(code));
    }
}
