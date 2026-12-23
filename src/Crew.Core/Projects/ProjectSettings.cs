using System.Text.Json;

namespace Crew.Core.Projects;

/// <summary>
/// A variable the project's runs and terminals get. A secret one's value is in the credential locker
/// (<see cref="Runs.RunConfigStore.SetProjectSecret"/>), never here.
/// </summary>
public sealed class ProjectVariable
{
    public string Name { get; set; } = "";
    /// <summary>The value; empty for a secret one (its value is in the locker).</summary>
    public string Value { get; set; } = "";
    public bool Secret { get; set; }

    public ProjectVariable Copy() => (ProjectVariable)MemberwiseClone();
}

/// <summary>
/// A repo's Project settings (the Git tab's Project settings tab), kept with its run configurations in Crew's local
/// state (<see cref="Runs.RunConfigStore"/>), never in the repo. Empty values mean "as Crew finds it": the venv the
/// project has, the package manager its lock file says, the formatter its pyproject.toml asks for, what ▶ runs. The
/// project's colour isn't here: it stays where Settings keeps it (ProjectColors).
/// </summary>
public sealed class ProjectSettings
{
    public const string On = "on", Off = "off", System = "system";

    // ---- Run ----
    /// <summary>What ▶ runs ("" what its framework runs: <see cref="ProjectRuns.GuessRun"/>).</summary>
    public string RunCommand { get; set; } = "";
    /// <summary>Where <see cref="RunCommand"/> runs: "" a terminal, "powershell", or an agent (CommandRunner's programs).</summary>
    public string RunProgram { get; set; } = "";
    /// <summary>
    /// Where ▶ opens the app: <see cref="On"/> Crew's browser (a tab beside the Git tab's files), <see cref="System"/>
    /// the computer's own browser, <see cref="Off"/> nowhere, "" Crew's browser when it's a web app.
    /// </summary>
    public string RunBrowser { get; set; } = "";
    /// <summary>The address it opens ("" the first local address the run prints).</summary>
    public string RunAddress { get; set; } = "";
    /// <summary>
    /// The project's other commands (build, lint, deploy, a script…): Home's Run button lists them, and one marked Merge
    /// is offered on the merge button of the project's pull requests. Their Project is unused (they're this project's).
    /// </summary>
    public List<Settings.ProjectCommand> Commands { get; set; } = [];
    /// <summary>A node project's package manager for its scripts (npm, pnpm, yarn, bun; "" guessed from the lock file).</summary>
    public string PackageManager { get; set; } = "";
    /// <summary>What Run tests runs ("" the guess: pytest, the test script, dotnet test …).</summary>
    public string TestCommand { get; set; } = "";

    // ---- Defaults for new run configurations ----
    /// <summary>The Python a new run configuration starts with ("" the project's venv, else python on PATH).</summary>
    public string PythonInterpreter { get; set; } = "";
    /// <summary>What runs a new node configuration: "node", "tsx", "bun" or a program's path ("" node, tsx for TypeScript).</summary>
    public string NodeRunner { get; set; } = "";

    // ---- Environment (every run and terminal of the project) ----
    /// <summary>.env files read into the environment, in order, from the repo's top ("/"). A missing one is skipped.</summary>
    public List<string> EnvFiles { get; set; } = [];
    /// <summary>More variables, after the files (they win).</summary>
    public List<ProjectVariable> Variables { get; set; } = [];
    /// <summary>Where runs and terminals start, from the repo's top ("" the repo).</summary>
    public string WorkDir { get; set; } = "";

    // ---- Terminal ----
    /// <summary>Terminals (Open in terminal, ▶, Run tests) start with the project's venv active, or its node_modules/.bin on PATH.</summary>
    public bool ActivateTools { get; set; } = true;

    // ---- Format ----
    /// <summary>"ruff", "black" or "prettier" first; "" what the project sets up (<see cref="Git.CodeFormat"/>).</summary>
    public string Formatter { get; set; } = "";
    /// <summary>Ctrl+S formats the file first (auto-save doesn't, so typing isn't moved under the cursor).</summary>
    public bool FormatOnSave { get; set; }

    // ---- Code ----
    /// <summary>More folders for imports (PYTHONPATH), from the repo's top, on top of the ones PyCharm's .idea marks.</summary>
    public List<string> SourceFolders { get; set; } = [];

    public const string Ruff = "ruff", Black = "black", Prettier = "prettier";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public ProjectSettings Copy()
    {
        var c = (ProjectSettings)MemberwiseClone();
        c.EnvFiles = [.. EnvFiles];
        c.SourceFolders = [.. SourceFolders];
        c.Variables = Variables.Select(v => v.Copy()).ToList();
        c.Commands = Commands.Select(x => x.In("")).ToList();
        return c;
    }

    /// <summary>The same settings (an edit undone: nothing to save).</summary>
    public bool SameAs(ProjectSettings other) => JsonSerializer.Serialize(this, Options) == JsonSerializer.Serialize(other, Options);

    /// <summary>Missing lists (an older or hand-edited file) as empty ones.</summary>
    public void Normalize()
    {
        EnvFiles = (EnvFiles ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        SourceFolders = (SourceFolders ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        Variables = (Variables ?? []).Where(v => v is not null && !string.IsNullOrWhiteSpace(v.Name)).ToList();
        foreach (var v in Variables) v.Value ??= "";
        Commands = (Commands ?? []).Where(c => c is not null).ToList();
        foreach (var c in Commands)
        {
            c.Title ??= "";
            c.Command ??= "";
            c.Program = string.IsNullOrWhiteSpace(c.Program) ? "terminal" : c.Program;
            c.Project = "";
            c.Run = false;
        }
        PackageManager ??= "";
        TestCommand ??= "";
        RunCommand ??= "";
        RunProgram ??= "";
        RunBrowser ??= "";
        RunAddress ??= "";
        PythonInterpreter ??= "";
        NodeRunner ??= "";
        WorkDir ??= "";
        Formatter ??= "";
    }
}
