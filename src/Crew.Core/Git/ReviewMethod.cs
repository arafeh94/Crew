namespace Crew.Core.Git;

/// <summary>
/// How Crew has a whole change reviewed, in Crew's own words, so it works with every Relay provider and agent: Claude
/// Code's code-review skill exists only there, and not in its read only mode. The Diff tab's review, a pull request's
/// AI review and Ask Claude's /code-review (for a model without the skill) all use it.
/// </summary>
public static class ReviewMethod
{
    public const string Steps = """
        1. Read the whole change first and work out what it is meant to do.
        2. Look for real bugs, one angle at a time:
           - each changed line: wrong conditions, missing awaits, null or empty values, off by one, errors swallowed;
           - what was removed: a check, a fallback or a cleanup that something still needs;
           - callers: search for every use of a function, field, route or setting whose behaviour, name or shape changed;
           - files that must agree: a model and its migration, an API and its client, a setting and where it is read;
           - state and timing: two at once, a retry, a failure halfway, data saved by the older version;
           - security: who may call it, input that is trusted, secrets or private data that get out.
        3. Try to prove each finding wrong: open the code it depends on, and look for a guard that already handles it.
           Keep it only if you can name the input or state that goes wrong and what happens then.
        4. Leave out style, taste, missing docs, and problems that were there before this change.
        """;
}
