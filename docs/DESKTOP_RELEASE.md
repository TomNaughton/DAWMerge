# Desktop release checks

## Build the candidate

Start with a clean checkout of the revision being qualified. Record the commit, operating system, processor, .NET SDK, Git, Git LFS, Perforce client and system webview versions. The CLI has its own independent release path. Changing a package or its contents invalidates its previous checksum.

```powershell
dotnet restore DAWMerge.slnx --locked-mode
dotnet build DAWMerge.slnx -c Release
dotnet test --solution DAWMerge.slnx -c Release --no-build
pwsh ./scripts/Publish-Desktop.ps1
```

The portable builds are in `artifacts/desktop`. System renderers remain on the user's computer. On each target run `python tests/desktop_package.py <rid> --stress` using its matching runtime identifier. Use Python 3 and a graphical session. On headless Linux prefix with `xvfb-run -a`. Keep the generated `<rid>-qualification.json` alongside the checksums. The desktop branch runs the full stress suite on push. CI compares all four reports for identical conflict identifiers and saved bytes. The CI workflow supports a manual stress run and retains test packages for seven days.

## Evidence by workflow

| Area | Where to start | Check and recovery | Repeatable evidence |
| --- | --- | --- | --- |
| Setup | Help, Version control → Setup | Check available clients, confirm server and identity, then select the workspace again after changing servers. | WorkspaceTests, desktop_vcs.py |
| Local merge | Projects | Choose three inputs. Preserve a separate output and reopen it. Reject stale or corrupt sources. | WorkspaceTests, ReviewSafetyTests |
| Large reviews | Merge → Guided or Professional | Preview the proposed group, defer one item and override another. Confirm, switch modes and undo. | --window-check, desktop_package.py |
| Recovery | Save review, Projects → Resume a review | Confirm saved choices and input hashes. Reopen a fresh review when an input changed. | --window-check, ReviewSafetyTests |
| Audio | Audio, Merge → Verify audio | Check missing evidence, mismatched renders, coverage, timestamps, clips, loudness and the offline report. | VerificationServiceTests, audio tests and manual listening |
| Git and LFS | Version control → Setup, Actions, Saved merges | Review attributes before staging. Use a fresh clone to prove the remote has the object. | LargeFilesTests, desktop_vcs.py |
| Perforce | Setup → Choose server, Actions, Share | Confirm workspace root and numbered changelist, then compare submitted bytes. Recheck open files after an interruption. | SharingTests, desktop_vcs.py --perforce |
| Sharing | Project policy, Share | Preview exact revisions and destination, check policy and evidence again on confirmation. Verify remote state before retrying. | SharingTests, desktop_vcs.py |
| Diagnostics | Tools | Run Diagnostics, inspect project settings, repair the specific client or allowlist, then retry. Keep probing opt-in. | CLI and CLAP policy tests |

The package test opens two independent desktop windows. Both check dialog names, analyze matching synthetic WAVs without starting playback, reject mismatched durations and complete a real local REAPER review, save and resume. The worker also resolves both sides of Ableton Live and DAWproject conflicts under long Unicode paths and checks that a one-sided edit keeps the original container bytes. It also generates display rows through 12,500 conflicts. The 600-member group must leave 401 open out of 1,000. Separate worker stress runs use synthetic REAPER files with deterministic track IDs and names containing Unicode. They compare conflict IDs, exact saved bytes and original inputs, with five timings per workload including worker startup. The nearest-rank 95th percentile with five runs is the maximum. Treat these as observations for the measured machine.

Run `python tests/desktop_vcs.py <executable>` with Git and Git LFS available. For Perforce add `--perforce` with p4 and p4d installed in a disposable environment. The helper creates a local test depot on loopback and a synthetic workspace. No third-party VCS binaries are distributed. Hosted credentials, expired tickets and a multi-user server require separate environment checks.

## Platform qualification

### Windows x64

Run `pwsh tests/desktop_windows.ps1` on a clean test account. It builds two MSIs, installs the first, opens the real UI, replaces the product with the second, verifies one registered product, exercises Git LFS and removes only test product IDs. The test refuses a pre-existing DAWMerge installation. Also test upgrade from the previous public version when one exists.

Use the Windows SDK SignTool with a trusted publisher certificate in the current user's personal store. The signing path verifies the executable and the installer, including their timestamps. The certificate thumbprint selects the certificate. No private key should be placed in the repository.

```powershell
./scripts/Package-Windows.ps1 -Release -CertificateThumbprint $env:DAWMERGE_CERT_THUMBPRINT -TimestampServer $env:DAWMERGE_TIMESTAMP_SERVER
```

Retest the resulting signed MSI on a clean system. The unsigned portable archive remains a development artifact.

### macOS Apple silicon and Intel

Use a native runner for each architecture. Run `bash scripts/Package-Mac.sh test` to create an ad hoc signed test image. Mount it read-only and copy the app into a test Applications folder. Check Finder launch, keyboard shortcuts, file selection, resume, quit, upgrade and removal. Verify Git LFS through the copied executable. Cross-publishing the archive alone cannot establish these results.

For distribution set `DAWMERGE_DEVELOPER_ID` to the full Developer ID Application identity and `DAWMERGE_NOTARY_PROFILE` to an existing notarytool Keychain profile. Run `bash scripts/Package-Mac.sh release` on each Mac. The script signs and submits the application and disk image to Apple, staples the tickets and checks Gatekeeper. Run this only for an authorized release. Verify the downloaded image and app on a clean Mac. Review the hardened runtime settings for the .NET JIT and native library loading before signing.

### Linux x64

Install the build tools dpkg and desktop-file-utils. Run `sh scripts/package-linux.sh` to package the portable binary. In a disposable Debian or Ubuntu desktop, install the DEB, launch through the application menu, reinstall it, run the native checks and remove the package. Verify that the launcher and program were removed and the user's review data remains. Check the declared dependency versions against every supported distribution. The standalone archive is also available for systems with compatible libraries.

## Disposable Perforce server

With p4 and p4d on the test host, run `python3 -B tests/desktop_vcs.py <desktop-executable> --perforce --ssl`. This creates a temporary loopback server, certificate and user. It checks first use, mismatched fingerprints, existing trust, sign-in after logout, workspace selection, submission policy, exact submitted content and a shelve, revert and unshelve round trip. Repeat without `--ssl` for the local unencrypted fixture. Enterprise identity providers and production certificates require separate testing.

## Release decision

Record native results separately for each architecture. Exercise both modes with all three formats, inaccessible and long paths, two open windows, large text, keyboard navigation, a screen reader, device changes and a missing audio device. Test the Git driver after an upgrade, mixed ordinary and DAW conflicts, interrupted transfers, Perforce shelves and SSL sign-in. Keep synthetic fixtures out of the distribution. Withhold publication for unexplained edits, wrong destinations, false audio verdicts, missing required platform results or failed signature checks. Generate SHA-256 checksums only after signing and final packaging. No build script publishes a GitHub release.
