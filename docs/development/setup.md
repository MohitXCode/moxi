# Development Setup

## Required Tools

- **Windows 10 or Windows 11** (required to build and run the WPF projects targeting `net10.0-windows`)
- **.NET 10 SDK** (version `10.0.100` or newer feature band on the `10.0.x` line, per `global.json`)
- **Git**
- **IDE (optional):** Visual Studio 2022/2026, JetBrains Rider, or VS Code with C# Dev Kit

## Install .NET 10 SDK

```powershell
winget install Microsoft.DotNet.SDK.10
```

Verify the installation in a new PowerShell window:

```powershell
dotnet --info
```

## Clone and Restore

```powershell
git clone https://github.com/MohitXCode/moxi.git
cd moxi
./scripts/setup.ps1
```
