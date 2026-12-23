# EveLens promotion and release

Use a trusted Windows checkout. The promotion script still uses pull requests to move a feature through alpha, beta and stable. Packaging and publication are separate. Alpha is local only.

## Prerequisites

- Install Git, GitHub CLI and the .NET 10.0.405 SDK with .NET 10.0.16. The scripts use the reviewed SDK through PATH or the side-by-side installation at `%LOCALAPPDATA%\EveLensBuild\dotnet\10.0.405`. Normal development retains the existing SDK selection.
- The release machine also needs the Windows SDK, SimplySign, Python 3.12 and a working WSL distribution. For Linux use curl and sha256sum. The macOS image requires mkfs.hfsplus, hfsplus and dmg as described in [make-dmg.sh](make-dmg.sh).
- The Windows signing certificate must be available to the signing account. The existing macOS signing home contains the private vault helper and the verified rcodesign 0.29.0 tool. Set `EVELENS_SIGNING_HOME` if that home is outside the usual evelens-secrets directory on the project drive. Never put signing keys or private ESI configuration in the source checkout.
- Use a dedicated build account. A fresh checkout prevents stale files entering a release. It does not isolate arbitrary contributor code from the build machine.

## Verify a committed change

Run these checks before promotion. They create a temporary checkout and restore signed packages into a fresh cache.

```powershell
.\scripts\test-release.ps1
.\scripts\verify-release.ps1 -Publish
```

The first command exercises the release policy offline. The second audits locked dependencies and framework packs, builds the solution, runs the complete suite and checks all three self-contained publish directories. It never signs, uploads or updates a branch. Omit `-Publish` for the same verification without the three platform publishes. The temporary outputs are discarded.

## Promote

Start from a clean, reviewed feature or fix branch. Commit the release inputs first. Run each command on the corresponding source branch and update your local branch from origin before the next step.

```powershell
.\scripts\promote.ps1 alpha -Message "Describe the change"
# From the updated alpha branch
.\scripts\promote.ps1 beta -Message "Ready for beta testing"
# From the updated beta branch
.\scripts\promote.ps1 stable -Message "Production release"
```

`-DryRun` verifies the source without pushing. A real promotion stamps version files on a temporary branch, tests the exact candidate, runs Git hooks and verifies the PR head, base and final merged tree. Resolve conflicts manually on the source branch. The script no longer accepts a build skip. A different target tip, an existing public tag, an invalid audit, a missing checkout or incomplete tests stop promotion.

## Package and publish

From the updated channel branch, use the committed version. For example, after promotion to stable run the following command.

```powershell
.\scripts\release.ps1 -Channel stable
```

An explicit `-Version` must match SharedAssemblyInfo.cs. A release dry run still builds and signs locally. Only local alpha or dry runs can request `-UnsignedMac`. Use the verification command above when signing is inappropriate.

The publisher repeats the checks. It verifies the pinned Velopack package, AppImage tool and runtime, signs the Windows installer, signs and notarizes the macOS bundle and disk image, and checks both update feeds. Only the named outputs from this build are eligible. They are also copied to `releases/`. The publisher verifies the GitHub draft's target and uploaded hashes before publishing. A failure leaves any draft private for investigation. Existing tags are never replaced.

## Maintaining the checks

- Keep the fork policy on the trusted base branch. It reads paths, modes and change types from a bare Git repository with no token permissions, without checking out or executing the proposed tree. Set repository rules to require it, maintainer review on protected inputs, and dismissal of stale reviews. Enable immutable releases on GitHub. These are server-side settings.
- Update the toolchain manifest, runtime property, dependency locks and exact guard expectations in a dedicated maintainer review. Confirm release hashes independently. NuGet signing certificate rotation requires reviewing the official [repository signature metadata](https://api.nuget.org/v3-index/repository-signatures/5.0.0/index.json).
- With the reviewed SDK, regenerate NuGet locks only during an intentional package change. The macOS single-file build adds SDK tooling. Keep its app lock separate.

```powershell
dotnet restore EveLens.sln --configfile nuget.config --force-evaluate
dotnet restore src/EveLens.Avalonia/EveLens.Avalonia.csproj --configfile nuget.config -p:RuntimeIdentifier=osx-arm64 -p:SelfContained=true --force-evaluate
```

- For the separate report service, use `npm ci --ignore-scripts` and `npm audit --omit=dev` in `services/report-webhook`.
- The local dashboard displays checks only. Promotion and release decisions always run the gates again.
