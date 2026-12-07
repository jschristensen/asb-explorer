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

Run `asb-explorer` and click "+ Add connection" to configure your Service Bus connection string.

## Keyboard Shortcuts

| Key | Action |
|-----|--------|
| `Tab` | Switch panels |
| `Enter` | Select / Expand |
| `Esc` | Back / Close |
| `Ctrl+Q` | Quit |

## Pi contributor widget

In a trusted Pi session in this repo, `/reload` loads the ticket widget above the editor. It follows tickets with claimed tasks first, then open tasks (newest ticket breaks ties). No unfinished tasks means no automatic widget.

- **Ctrl+Alt+T** or `/ticket toggle`: hide/show the entire widget without changing its pin.
- Click the ticket header in fullscreen Pi, or use `/ticket plan` in either mode, to read the saved plan in a focused Markdown dialog. Scroll with ↑/↓ or PgUp/PgDn; Esc dismisses it even if focus has moved back to the editor. Opening the plan does not fold the tasks.
- `/ticket <id>`: pin a ticket for this session, even if it is complete.
- `/ticket auto`: resume following active work.

The widget reads local project memory without changing tickets or tasks. Changes from other workers appear within a few seconds.

## License

MIT
