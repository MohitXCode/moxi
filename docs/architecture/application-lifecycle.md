# Application Lifecycle

Moxi uses `Microsoft.Extensions.Hosting` to manage service lifetimes and shutdown cleanly on the WPF STA thread.

```mermaid
sequenceDiagram
    participant OS as Windows
    participant Prog as Program.Main
    participant Host as IHost (DI)
    participant App as App / MainWindow

    OS->>Prog: Start process [STAThread]
    Prog->>Host: Build & Start
    Prog->>Host: Resolve App & MainWindow
    Prog->>App: app.Run(mainWindow)
    App->>App: Center notch at top of primary display
    OS->>App: User clicks Close
    App-->>Prog: Run() returns
    Prog->>Host: StopAsync(2s timeout) & Dispose
```

## Key Behaviors

- **Startup:** `Program.Main` builds the DI container, starts the host, resolves `App` and `MainWindow`, and enters the WPF dispatcher loop.
- **Window placement:** On `Loaded`, `MainWindow` queries `IPlatformWindowService.GetDisplays()` and anchors itself at the top center of the primary monitor.
- **Shutdown:** Closing the window ends `app.Run()`, triggering a bounded `host.StopAsync(TimeSpan.FromSeconds(2))` and full container disposal.
- **Planned:** Sleep/resume handling, display-change events, system tray lifecycle, and background task cancellation.
