namespace Crew.App.Services;

/// <summary>
/// The diff view's code colours, PyCharm's dark theme (Darcula, new UI): keywords orange, strings green, numbers
/// teal, comments grey, function names blue, built-in types lilac, self/this purple, decorators olive, constants
/// purple, tags gold; in Python also keyword arguments rust, docstrings sage italic and __dunder__ names magenta.
/// Monaco colours the code (see <see cref="Views.MonacoDiffView"/>); these are its colours on a dark theme.
/// </summary>
public static class Syntax
{
    public const string Keyword = "#CF8E6D", Str = "#6AAB73", Number = "#2AACB8", Comment = "#7A7E85",
        Function = "#56A8F5", Builtin = "#8888C6", Self = "#94558D", Decorator = "#B3AE60", Constant = "#C77DBB",
        Tag = "#D5B778", Plain = "#BCBEC4", Kwarg = "#AA4926", Doc = "#5F826B", Dunder = "#B200B2";
}
