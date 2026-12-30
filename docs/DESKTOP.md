# DAWMerge desktop

DAWMerge opens in its own desktop window. The application contains the interface, merge engine and .NET runtime. Local project review works offline without a browser, extension, server, terminal or version control client. Team workflows use your installed Git, Git LFS or Perforce tools.

## Open DAWMerge

On Windows, open the MSI to install for your account, then launch DAWMerge from Start. On Debian or Ubuntu, open the DEB with your software installer and launch DAWMerge from Applications. For a macOS disk image, open it and drag DAWMerge into Applications.

For portable builds, extract the archive before opening the application. Keep it in a permanent location if you plan to install the Git merge driver.

| Platform | Open | System component |
| --- | --- | --- |
| Windows x64 | Double-click **DAWMerge.Desktop.exe** | Microsoft WebView2 Runtime |
| macOS Apple silicon or Intel | Drag **DAWMerge.app** to Applications and open it | Apple WebKit |
| Linux x64 | Open **DAWMerge.Desktop** with your file manager. Preserve its executable permission. | GTK 3 and WebKitGTK 4.1 (WebKit 2.40 or newer) |

Development archives and test installers are unsigned. Operating system security settings may prevent launch. Install missing system components through your operating system's software manager. The app uses the system webview for rendering and keeps the interface embedded in the executable. Look for **Local engine connected** in Projects. Open **Help** or press **F1** for guidance and version information.

If upgrading from the extension preview, remove the old extension and uninstall its managed Git integration before moving the old helper. Reinstall the integration from the standalone app. Existing saved reviews remain in their original local data folder.

## Review a project

Choose the original, your edit and your collaborator's edit. They must be the same format. Use **Review changes**. Inspect the project settings before reviewing a trusted workspace. Keep plugin probing disabled unless you trust the installed plugins and have reviewed the allowlist. An automatic choice such as preferring your track name can appear under **Automatic resolutions**.

**Guided** walks open conflicts one at a time. **Professional** adds a sortable table, inline decisions and expanded evidence. Both views use one session. Search and **Open only** change visibility. **Next open** can clear a filter to find a hidden decision.

Group previews include visible unresolved field conflicts with a matching track, field and options. Review the listed members, set exceptions or leave individual items open, then confirm. Undo reverses one recorded edit or group. Project-wide and opaque decisions stay separate.

**Save a copy** defaults to a fresh destination. Replacing an existing file requires explicit confirmation. Keep the sources available for rechecking. **Save review** writes a standalone snapshot including private project inputs and decisions to the local application data folder under `DAWMerge/Reviews`. **Resume a review** revalidates the originals. Uncheckpointed changes are in memory only. There is no automatic cleanup of review folders.

**Audio** compares two user-selected WAV renders at 48 kHz. The app resamples both renders for inspection. You can view waveforms and analyze a selection without an output device. Press Play to connect to your system output, including after switching devices. The difference monitor applies half gain. Auditioning never certifies a merge. **Verify audio** stores a review and runs verification for that snapshot. Check coverage, warnings and the offline report. A snapshot verdict does not authorize sharing an arbitrary file.

Use zoom, loop and A/B switching to inspect a passage. Select a shorter passage if analysis exceeds 2.5 million channel samples. For verification, attach the matching renders to the review and inspect per-track coverage and clips. A missing render is never proof that the mix sounds correct.

## Work with a team

Choose **Version control → Setup → Check installed tools**. After installing a missing client, reopen the app and check again. Set **Author name** and **Author email** for a new Git repository before committing. For Perforce, use **Choose server** to select a port and user for the current window, then check the connection and select the workspace root. Server selection clears the previous workspace selection.

For a new self-signed Perforce server, confirm the SSL address and fingerprint independently with the server administrator. Use **Trust SSL server** to repeat the selected address and enter that fingerprint. The app checks the presented fingerprint before asking the Perforce client to save trust. It stops if the existing key changed, the fingerprint differs, or it cannot recognize the English first-connection response. Ask the administrator about key changes before signing in.

**Tools** exposes project inspection, comparison, saved state, audio, diagnostics, Git integration and Perforce resolution. Use absolute paths and a trusted project folder. Review the options and destination before confirming.

**Version control** uses installed Git, Git LFS or Perforce clients. Git uses your configured credentials. Open or clone a repository, inspect history, manage branches and remotes, review staged files and commit. Check LFS tracking, local storage and missing objects before merging. Fetch missing content before retrying a review. For Perforce, check the server, user and workspace, sign in, then review streams, pending changes and shelves. Select a numbered changelist for submission.

Open a saved repository conflict in either editor. Saving decisions and applying them to the working file are separate steps. Inspect the result before staging in Git or accepting a Perforce resolution. If another editor changed the project or saved decisions, reopen the review.

### Sharing policy

Review the destination and outgoing versions before pushing or submitting. DAWMerge checks the current workspace policy in `.dawmerge-sharing.json`. Include that file in version control to share the setting. These checks apply to the desktop sharing workflow. Other clients can bypass them.

| Verification | Standard (default) | Require evidence | Strict |
| --- | --- | --- | --- |
| Verified | Allow | Allow | Allow |
| Verified with warnings | Confirm | Confirm | Block |
| Pending, no audio | Confirm | Block | Block |
| Failed | Return to review | Block | Block |

Changing the destination, content or policy invalidates the preview. Recheck the outgoing versions before confirming again.

## Development and release checks

Build the solution in Release. The framework-dependent test build is in `src/DAWMerge.Desktop/bin/Release/net10.0`. To prepare self-contained archives in `artifacts/desktop`, use PowerShell 7.4 or later. Omit the runtime argument to build all four targets.

```powershell
pwsh ./scripts/Publish-Desktop.ps1 -Runtime win-x64
```

Run `python tests/desktop_package.py win-x64` on the matching host after packaging. The test opens a real window, switches modes, recovers a checkpoint and exercises a 600-item group within 1,000 generated conflicts. It checks the worker separately with a 250-conflict project. Linux CI uses a virtual display. The solution tests cover all three adapters, stale checkpoints, illegal choices, output collisions and empty Perforce selection.

For a real high-count exercise, generate three REAPER files with matching unique track IDs and a different volume on each side for every track. Run 10, 100, 1,000 and 10,000 tracks. Check the actual engine conflict count, choose the collaborator version for every ID and count the emitted volume values in the saved file. Test group exceptions separately with many edits on one track. Keep synthetic data and browser profiles outside the repository.

## Remove DAWMerge

Uninstall managed Git integration in Tools before removing the application. For installed packages, remove DAWMerge through Windows Installed apps or the Linux software manager. For macOS or portable copies, remove the application itself. Preserve saved reviews until they are no longer needed. The standalone app makes no browser registrations.
