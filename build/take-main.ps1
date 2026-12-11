# Puts a clone on GitHub's main, whatever state it is in: the Update button's click means "give me that version"
# (build\update.ps1 runs this). Nothing is thrown away:
#   - local changes go to the stash          (git stash list)
#   - commits that aren't on GitHub's main   stay on their branch; those on main itself, or on none, get a branch
#                                            of their own, before-update-<time>
#   - untracked files stay where they are; one that main also has goes to the stash with the changes
param([Parameter(Mandatory)][string]$Root)
$ErrorActionPreference = 'Stop'

# A name of its own, so it also works where git has no user set.
$base = '-C', $Root, '-c', 'user.name=Crew', '-c', 'user.email=crew@localhost', '-c', 'core.quotepath=off'
function Invoke-Git {
    git @base @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args[0]) failed (see above)." }
}
function Test-OnGitHub($commit) {
    git @base merge-base --is-ancestor $commit origin/main
    return $LASTEXITCODE -eq 0
}

Invoke-Git fetch --quiet origin main
$stamp = Get-Date -Format 'yyyy-MM-dd-HHmmss'

# Untracked files main would write over.
$theirs = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
Invoke-Git ls-tree -r --name-only origin/main | ForEach-Object { [void]$theirs.Add($_) }
$inTheWay = @(Invoke-Git ls-files --others --exclude-standard | Where-Object { $theirs.Contains($_) })
if ($inTheWay.Count -gt 0) { Invoke-Git add '--' @inTheWay }

if (Invoke-Git status --porcelain --untracked-files=no) {
    Invoke-Git add --update # settles a merge left half done, which can't be stashed
    Invoke-Git stash push --quiet -m "Crew update $stamp"
    Write-Host "Local changes are kept in the stash: Crew update $stamp"
}

# Commits only this clone has: main is moved below, and a detached HEAD has no branch to hold them.
$keep = @()
git @base show-ref --verify --quiet refs/heads/main
if ($LASTEXITCODE -eq 0) { $keep += 'refs/heads/main' }
if ((Invoke-Git rev-parse --abbrev-ref HEAD) -eq 'HEAD') { $keep += 'HEAD' }
foreach ($commit in $keep) {
    if (Test-OnGitHub $commit) { continue }
    $name = "before-update-$stamp" + $(if ($commit -eq 'HEAD') { '-detached' })
    Invoke-Git branch $name $commit
    Write-Host "Commits that aren't on GitHub are kept on the branch $name"
}

git @base checkout --quiet --force -B main origin/main
# main is open in another worktree: take the same commit without the branch.
if ($LASTEXITCODE -ne 0) { Invoke-Git checkout --quiet --force --detach origin/main }
$global:LASTEXITCODE = 0
