using Crew.Core.Text;

namespace Crew.Core.Tests;

public class ImportFixTests
{
    private const string Course = """"
        """Course reads."""
        from datetime import datetime

        from app.core.db import Session
        from app.models import (
            Course,
            Teacher,
        )

        def list_courses():
            return TenantGuard.check()
        """";

    [Fact]
    public void Python_imports_from_the_defining_module_after_the_last_import()
    {
        var fix = ImportFix.For("TenantGuard", "app/core/tenant.py", "class TenantGuard:", "app/crud/course.py", Course)!;
        Assert.Equal(new ImportEdit("from app.core.tenant import TenantGuard", 9, "from app.core.tenant import TenantGuard", false), fix);
    }

    [Fact]
    public void Python_adds_the_name_to_an_import_from_the_same_module()
    {
        var fix = ImportFix.For("Engine", "app/core/db.py", "class Engine:", "app/crud/course.py", Course)!;
        Assert.Equal(new ImportEdit("Import Engine from app.core.db", 4, "from app.core.db import Session, Engine", true), fix);
    }

    [Fact]
    public void Python_offers_nothing_when_the_name_is_imported_or_defined_here()
    {
        Assert.Null(ImportFix.For("Teacher", "app/models/teacher.py", "class Teacher:", "app/crud/course.py", Course)); // in the ( ) block
        Assert.Null(ImportFix.For("datetime", "app/util/datetime.py", "def datetime():", "app/crud/course.py", Course));
        Assert.Null(ImportFix.For("list_courses", "app/crud/course.py", "def list_courses():", "app/crud/course.py", Course));
    }

    [Theory]
    [InlineData("app/core/tenant.py", "app/crud/course.py", "from app.x import y", "app.core.tenant")]
    [InlineData("app/core/__init__.py", "app/crud/course.py", "", "app.core")]
    [InlineData("backend/app/core/tenant.py", "backend/app/crud/course.py", "from app.x import y", "app.core.tenant")] // the imports start below backend/
    [InlineData("backend/app/core/tenant.py", "backend/app/crud/course.py", "", "backend.app.core.tenant")] // nothing says so
    public void Python_module_paths_follow_the_files_own_imports(string definedIn, string source, string imports, string module) =>
        Assert.Equal(module, ImportFix.PyModule(definedIn, source, imports.Split('\n')));

    [Fact]
    public void Python_goes_after_the_docstring_when_the_file_has_no_imports()
    {
        const string text = "\"\"\"Helpers.\n\nMore words.\n\"\"\"\n\nX = 1\n";
        Assert.Equal(5, ImportFix.For("Y", "app/y.py", "class Y:", "app/h.py", text)!.Line);
        Assert.Equal(1, ImportFix.For("Y", "app/y.py", "class Y:", "app/h.py", "X = 1\n")!.Line);
    }

    [Fact]
    public void Script_imports_follow_the_files_quotes_and_semicolons()
    {
        const string text = "'use client'\nimport React from \"react\"\nimport {\n  useState,\n} from \"react\"\n\nexport function Page() {}\n";
        var fix = ImportFix.For("Button", "src/ui/Button.tsx", "export function Button() {", "src/pages/Home.tsx", text)!;
        Assert.Equal(new ImportEdit("import { Button } from \"../ui/Button\"", 6, "import { Button } from \"../ui/Button\"", false), fix);
        var plain = ImportFix.For("api", "src/api/index.js", "export default api;", "src/main.js", "import x from './x';\nrun();\n")!;
        Assert.Equal("import api from './api';", plain.Text); // a default export, /index left out
        Assert.Equal(2, plain.Line);
    }

    [Fact]
    public void Script_offers_nothing_when_the_name_is_imported()
    {
        const string text = "import { a, Button } from './ui';\nconst { b } = require('./b');\n";
        Assert.Null(ImportFix.For("Button", "src/ui/Button.js", "export function Button", "src/x.js", text));
        Assert.Null(ImportFix.For("b", "src/b.js", "export const b = 1", "src/x.js", text));
    }

    [Theory]
    [InlineData("src/pages/Home.tsx", "src/ui/Button.tsx", "../ui/Button")]
    [InlineData("src/a.js", "src/b.js", "./b")]
    [InlineData("src/a.js", "src/lib/c/index.ts", "./lib/c")]
    [InlineData("a.js", "b.mjs", "./b")]
    public void Script_paths_are_relative(string source, string definedIn, string expected) =>
        Assert.Equal(expected, ImportFix.Relative(source, definedIn));

    [Fact]
    public void Other_languages_get_no_import()
    {
        Assert.Null(ImportFix.For("X", "src/X.cs", "class X", "src/Y.cs", "using System;\n"));
        Assert.False(ImportFix.Handles("src/Y.cs"));
    }
}
