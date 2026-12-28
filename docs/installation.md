# Installation

CSharpFar runs on Windows, Linux, and macOS. Packaged release builds are self-contained, so installing the .NET runtime is not required.

## macOS / Homebrew

Homebrew remains the package and verification mechanism for the macOS GUI distribution. The recommended installer is a small orchestration layer around the existing Cask.

### Recommended application install or update

With Homebrew already installed, run:

```bash
curl -fsSL https://dimonsmart.github.io/CSharpFar/install-macos.sh | bash
```

The same command is used for first installation and later updates. It:

- checks that it is running on macOS;
- finds Homebrew from `PATH`, `/opt/homebrew/bin/brew`, or `/usr/local/bin/brew`;
- adds `dimonsmart/csharpfar` when the tap is missing;
- runs `brew update`;
- installs or upgrades only `dimonsmart/csharpfar/csharpfar-app` in `/Applications`;
- refuses to overwrite an existing `/Applications/CSharpFar.app` that is not managed by Homebrew;
- removes `com.apple.quarantine` only from CSharpFar;
- verifies the installed `Contents/Resources/csharpfar --version`.

The installer never installs Homebrew automatically and never runs an unscoped `brew upgrade`.

The quarantine removal is a temporary workaround for the current unsigned and non-notarized application. It must be removed when Developer ID signing and notarization are introduced.

### Manual Homebrew application install

CSharpFar uses the main repository itself as a custom Homebrew tap:

```bash
brew tap dimonsmart/csharpfar https://github.com/DimonSmart/CSharpFar.git
brew install --cask dimonsmart/csharpfar/csharpfar-app
```

Homebrew selects the matching self-contained application archive automatically:

- Apple Silicon (`arm64`) uses `CSharpFar-v<version>-osx-arm64-app.zip`;
- Intel (`x86_64`) uses `CSharpFar-v<version>-osx-x64-app.zip`.

The Cask installs `CSharpFar.app` into Applications. Opening it from Finder, Dock, Spotlight, or Launchpad creates a CSharpFar-owned window with an embedded terminal and a real PTY; Kitty and Terminal.app are not required.

A direct manual Cask installation does not automatically clear quarantine. Because the application is currently unsigned and not notarized, recent macOS versions may require the standard Gatekeeper workflow:

1. Try to open `CSharpFar.app`, then dismiss the warning.
2. Open **System Settings → Privacy & Security**.
3. Use **Open Anyway** for CSharpFar and authenticate if requested.
4. Confirm the launch.

Manual update:

```bash
brew update
brew upgrade --cask dimonsmart/csharpfar/csharpfar-app
```

Uninstall:

```bash
brew uninstall --cask dimonsmart/csharpfar/csharpfar-app
```

### In-app update

For the standard Homebrew-managed application installed at:

```text
/Applications/CSharpFar.app
```

**About → Update now** is shown when a newer GitHub release exists and the currently running process is that exact Cask application. The update flow uses Homebrew rather than downloading or replacing the app itself:

1. `brew update`;
2. read the Cask version with `brew info --cask --json=v2`;
3. wait rather than upgrade if Homebrew metadata still trails the GitHub release;
4. `brew upgrade --cask --no-quit --appdir=/Applications csharpfar-app`;
5. verify the installed binary version;
6. clear and verify CSharpFar's quarantine attribute;
7. relaunch `/Applications/CSharpFar.app` and exit the old process.

For a manual copy, CLI Formula, development build, different application copy, or custom Homebrew `--appdir`, About keeps **Open release page** and does not offer self-update.

### Command-line installation

Install the CLI Formula when only the terminal command is needed:

```bash
brew install dimonsmart/csharpfar/csharpfar
```

The Formula selects the matching self-contained release automatically:

- Apple Silicon (`arm64`) uses the `osx-arm64` CLI release;
- Intel (`x86_64`) uses the `osx-x64` CLI release.

Then run:

```bash
csharpfar
```

Verify the installation:

```bash
csharpfar --version
csharpfar --self-test
```

Upgrade with:

```bash
brew update
brew upgrade dimonsmart/csharpfar/csharpfar
```

Uninstall with:

```bash
brew uninstall dimonsmart/csharpfar/csharpfar
```

The Formula and Cask can coexist: the Formula provides the `csharpfar` command while the Cask provides `CSharpFar.app` for Finder/Applications.

Both Homebrew packages are generated from SHA-256 checksums of the matching GitHub Release assets. After a successful Release workflow, the Homebrew workflow refreshes `Formula/csharpfar.rb` and `Casks/csharpfar-app.rb` on `main` automatically.

Because the repository name does not use Homebrew's `homebrew-<tap>` naming convention, the first manual `brew tap` command includes the explicit Git URL.

### CLI command PATH and Unix shell options

CSharpFar may be launched from Finder, Dock or an external terminal with a
reduced `PATH`. On macOS, user-launched shell commands, registered
PowerShell aliases (`ps:` / `pwsh:`), and executable files launched from
panels receive one consistent effective `PATH`.

The default `shell.macOsPathMode` is `auto`:
- **Finder/Dock/Spotlight app launch:** load the user's `PATH` **once**
  from the login interactive shell (supported: zsh/bash), including custom
  directories defined in `~/.zshrc` or `~/.zprofile`. User PATH order wins;
  missing inherited directories and existing Homebrew directories are appended.
- **Direct CLI, IDE, or SSH launch:** do not run a shell probe; preserve the
  inherited PATH and append missing existing Homebrew directories.
- **Shell probe fails:** fall back to the inherited-plus-Homebrew policy after
  a bounded attempt (up to 3 seconds). No terminal commands are blocked
  indefinitely by a shell startup script.

The other options are `appendStandard` (never probe, preserve inherited PATH
verbatim, append existing `/opt/homebrew/bin`, `/usr/local/bin`,
`/opt/homebrew/sbin`, `/usr/local/sbin` in that order) and `inherited`
(never probe, do not override child PATH). If inherited PATH is missing,
`appendStandard` uses `/usr/bin:/bin:/usr/sbin:/sbin` first. An unknown mode
warns and falls back to `appendStandard`.

Old settings files with `appendStandard` migrate **once** to `auto`.
Earlier versions saved the old default value, so the migration cannot
distinguish an explicit opt-out from the previous default. To retain the
previous behavior, set `"macOsPathMode": "appendStandard"` **after**
migration. `inherited` remains unchanged. The store records
`shell.macOsPathMigrationVersion` to avoid repeated migrations.

Changes take effect after restarting CSharpFar. The application process
environment, system updaters, aliases/functions, and detached file
associations are not changed. PATH probe diagnostics (without full PATH values)
are available in the diagnostic report and terminal diagnostics.

On macOS and Linux, `shell.argumentsFormat` specifies Unix shell flags
rather than a command-line template. Supported examples are `-c`, `-lc`,
`-lic`, `-l -c`, `-c {0}`, and `-l -c {0}`. The optional `{0}` must
be the last separate token; the user command is passed as **one argument**
after the flags, never interpolated into the format. Only short alphabetic
options are accepted, with a single final `c`. Invalid options fall back
to `-c` with a warning. The default remains `/bin/sh` with `-c`.

For example, to request a zsh login shell, configure:

```json
"shell": {
  "executable": "/bin/zsh",
  "argumentsFormat": "-lc",
  "macOsPathMode": "auto"
}
```

A login shell does not necessarily read interactive startup files:
`zsh -lc` reads `.zprofile`, but not normally `.zshrc`. Use `-lic`
only intentionally: startup scripts can expect an interactive terminal.
The auto PATH policy can resolve tools added to PATH by shell startup
scripts (including version managers), but it does not import their other
environment variables or shell aliases/functions. Startup scripts that require
TTY input may fail and activate the documented fallback.
Windows `cmd.exe` handling is unchanged.

### Standalone macOS application and CLI

The macOS application contains an AppKit desktop host and the same self-contained
`csharpfar` CLI binary as the portable release. Finder and Dock start the
embedded terminal; a direct CLI invocation in Kitty, Terminal.app, SSH, or
another TTY stays in that terminal. Finder, Dock, and Spotlight launch the native `CSharpFarHost` Mach-O entry point directly;
no shell-script launcher is included in the app. Run `--version` and
`--check-system-git` through `Contents/Resources/csharpfar` without opening a window.

Existing `application.preferredMacOsTerminal` values in `settings.json` are
preserved but ignored by the desktop host. The obsolete preference is no longer
shown in settings. For testing a separate instance after update, use:

```bash
open -n /Applications/CSharpFar.app
```

### Terminal diagnostics for the macOS app

The executable inside `CSharpFar.app` can be launched directly from a real
terminal. This is the correct way to run terminal diagnostics because it keeps
stdin/stdout attached to the terminal emulator's TTY:

```bash
/Applications/CSharpFar.app/Contents/Resources/csharpfar --check-terminal
```

To inspect keyboard bytes and verify enhanced keyboard handling, run:

```bash
/Applications/CSharpFar.app/Contents/Resources/csharpfar --check-terminal --input-lab
```

The Input Lab uses the same production keyboard profile as CSharpFar and, when
the terminal supports the Kitty keyboard protocol, reports the requested and
confirmed flags together with Enter, Shift+Enter, Ctrl+Enter, and
Ctrl+Shift+Enter observations.

To diagnose macOS Git / Command Line Tools architecture mismatches, run:

```bash
/Applications/CSharpFar.app/Contents/Resources/csharpfar --check-system-git
```

This prints the CSharpFar process architecture, then launches Apple's
`/usr/bin/git --version` through the same Unix shell command builder used
for typed CSharpFar commands. A nonzero exit status means the launch failed.
This deliberately tests the macOS Git shim rather than any Homebrew Git.


### Enhanced keyboard reporting

The desktop host embeds SwiftTerm and negotiates the Kitty keyboard protocol
with the bundled CLI. The protocol does not require the Kitty application.
Standalone modifier press/release, text input, focus changes, and IME should be
verified on a real Mac, as described in
[macOS standalone validation](macos-standalone-validation.md).

Portable CLI users can still use Kitty for enhanced keyboard reporting.
CSharpFar requests profile **27**, which includes key press, repeat, release,
and standalone modifier information. A terminal that confirms only profile
**25** does not provide the full modifier lifecycle.

## Releases

Published releases provide:

- a self-contained `win-x64` ZIP archive;
- a self-contained `linux-x64` tar.gz archive;
- a self-contained `osx-arm64` CLI tar.gz archive for Apple Silicon;
- a self-contained `osx-x64` CLI tar.gz archive for Intel Macs;
- an unsigned `CSharpFar.app` ZIP archive for Apple Silicon;
- an unsigned `CSharpFar.app` ZIP archive for Intel Macs;
- a Debian package for Linux.

The macOS app bundles contain an AppKit/SwiftTerm terminal host and the same self-contained `csharpfar` executable as the CLI release, without requiring a separately installed terminal.

See the [GitHub Releases](https://github.com/DimonSmart/CSharpFar/releases) page for available versions and checksums.

## Ubuntu / Debian

The simplest installation method is the CSharpFar APT repository:

```bash
curl -fsSL https://dimonsmart.github.io/CSharpFar/install.sh | sh
```

Then run:

```bash
csharpfar
```

Verify the installation:

```bash
csharpfar --version
csharpfar --self-test
```

The published APT package currently targets amd64.

### Manual APT setup

```bash
sudo install -m 0755 -d /etc/apt/keyrings
curl -fsSL https://dimonsmart.github.io/CSharpFar/apt/csharpfar-archive-keyring.gpg | sudo tee /etc/apt/keyrings/csharpfar.gpg > /dev/null
echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/csharpfar.gpg] https://dimonsmart.github.io/CSharpFar/apt stable main" | sudo tee /etc/apt/sources.list.d/csharpfar.list > /dev/null
sudo apt update
sudo apt install csharpfar
```

## Build from source

Requirements:

- .NET 10 SDK;
- a supported Windows, Linux, or macOS terminal.

From the repository root:

```bash
dotnet restore CSharpFar.slnx
dotnet build CSharpFar.slnx
```

Run the Windows host:

```bash
dotnet run --project src/CSharpFar.Host.Windows/CSharpFar.Host.Windows.csproj
```

Run the Linux host:

```bash
dotnet run --project src/CSharpFar.Host.Linux/CSharpFar.Host.Linux.csproj
```

Run the macOS host:

```bash
dotnet run --project src/CSharpFar.Host.MacOs/CSharpFar.Host.MacOs.csproj
```


## Saved passwords

CSharpFar uses the operating system's credential storage for saved FTP/FTPS,
SFTP and plugin passwords. Windows uses current-user DPAPI; macOS uses the
login Keychain; Linux requires libsecret and a running desktop Secret Service
(such as GNOME Keyring or a compatible KWallet service) with its default
collection available and unlocked. On Debian/Ubuntu install `libsecret-1-0`
and a suitable Secret Service implementation if your desktop does not already
provide them. These dependencies are optional for file management and
temporary connections without saved passwords.

On Unix the old `credentials/*.txt` files are migrated individually when
accessed. A file is removed only after the same password is saved and read
back from the vault. If the Keychain/keyring is locked, unavailable or denies
access, CSharpFar reports the error and retains the legacy file; it will not
read that file as a fallback. Unlock the vault and retry, or use a temporary
connection. New plaintext credential files are no longer created.
If old passwords were exposed in backups or other copies, rotate them; migration
does not securely erase historical snapshots.
