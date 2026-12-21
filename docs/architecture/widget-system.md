# Widget System

Widgets are modular productivity tools hosted inside the Moxi notch.

## Current Contract (`0.1.0-dev`)

In `Moxi.Core.Widgets`:

- `IMoxiWidget` defines stable metadata: `Id`, `DisplayName`, `Description`, and `DefaultOrder`.
- `WidgetRegistry` collects registered `IMoxiWidget` instances from DI, rejects duplicate IDs (case-insensitive), and returns them sorted by `DefaultOrder` then `DisplayName`.
- `ClockWidgetDescriptor` (`moxi.clock`) in `Moxi.Widgets` is registered in `Program.cs` to validate the full DI -> Registry -> ViewModel -> UI pipeline.

## Adding a Widget (Current Pattern)

1. Create a folder under `src/Moxi.Widgets/<WidgetName>/`.
2. Implement `IMoxiWidget` with a unique `moxi.<name>` identifier.
3. Register it as `services.AddSingleton<IMoxiWidget, YourWidgetDescriptor>()` in `src/Moxi.App/Program.cs`.
4. Add unit/integration tests verifying registration and any core logic.

## Planned Evolution

Interactive widget views, lazy activation/deactivation when the notch collapses, background event subscriptions, and user-configurable ordering/visibility will be added in the Productivity Widgets and Customization milestones.
