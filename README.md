# ASB Explorer

A terminal UI for exploring Azure Service Bus queues, topics, and subscriptions.

## Installation

### macOS / Linux

```bash
curl -fsSL https://raw.githubusercontent.com/jschristensen/asb-explorer/main/scripts/install.sh | bash
```

Install a specific version:

```bash
curl -fsSL https://raw.githubusercontent.com/jschristensen/asb-explorer/main/scripts/install.sh | bash -s v0.1.0
```

### Windows

```powershell
irm https://raw.githubusercontent.com/jschristensen/asb-explorer/main/scripts/install.ps1 | iex
```

### Manual Download

Download from [GitHub Releases](https://github.com/jschristensen/asb-explorer/releases):

| Platform | File |
|----------|------|
| Windows x64 | `asb-explorer-win-x64.zip` |
| macOS Intel | `asb-explorer-osx-x64.tar.gz` |
| macOS Apple Silicon | `asb-explorer-osx-arm64.tar.gz` |
| Linux x64 | `asb-explorer-linux-x64.tar.gz` |

Extract and add to your PATH.

## Usage

Run `asb-explorer` and click "+ Add connection". To keep the connection string out of the profile file, set an environment variable in the environment that launches the app and enter its reference, for example `env:ASB_CONNECTION`. Only the reference is saved; the app reads the variable when opening a broker connection. Variable names may contain ASCII letters, digits and underscores and cannot begin with a digit.

You can still enter a connection string directly, but it is saved in plaintext. Existing plaintext profiles continue to work and are not automatically migrated. If `~/.config/asb-explorer/connections.json` is invalid or unreadable, startup reports the file rather than overwriting it. Back it up, repair its JSON or permissions, and restart.

## Keyboard Shortcuts

| Key | Action |
|-----|--------|
| `Tab` | Switch panels |
| `Enter` | Select / Expand |
| `Esc` | Back / Close |
| `Ctrl+Q` | Quit |

## Checking C# changes

Install [uv](https://docs.astral.sh/uv/getting-started/installation/) (for example, `brew install uv` on macOS). Before handing off a C# edit, run `./scripts/check-semgrep.sh` in Bash. The first run downloads the pinned Semgrep Community Edition and Python if needed. No Semgrep account is required.

The command tests the rules in `.semgrep/`, then scans the application C# source. It fails on new **or existing** violations and on scanner errors. Follow the diagnostic at the reported file and line, rerun the check, and run the .NET tests separately.

## Pi contributor widget

In a trusted Pi session in this repo, `/reload` loads the ticket widget above the editor. It follows tickets with claimed tasks first, then open tasks (newest ticket breaks ties). No unfinished tasks means no automatic widget.

- **Ctrl+Alt+T** or `/ticket toggle`: hide/show the entire widget without changing its pin.
- Click the ticket header in fullscreen Pi, or use `/ticket plan` in either mode, to read the saved plan in a focused Markdown dialog. Scroll with ↑/↓ or PgUp/PgDn; Esc dismisses it even if focus has moved back to the editor. Opening the plan does not fold the tasks.
- `/ticket <id>`: pin a ticket for this session, even if it is complete.
- `/ticket auto`: resume following active work.

The widget reads local project memory without changing tickets or tasks. Changes from other workers appear within a few seconds.

## License

MIT
