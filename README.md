# WallhavenTray

A minimalist, lightweight Windows system tray application that lets you browse, fetch, and set desktop wallpapers directly from [Wallhaven](https://wallhaven.cc).

Built with **C#**, **.NET 8**, and **Windows Forms**.

## Features

- **Runs in Background:** Sits unobtrusively in your system tray without cluttering the taskbar.
- **Quick Wallpaper Change:** Fetch and set high-resolution wallpapers directly to your desktop.
- **Native & Lightweight:** Fast startup and minimal memory footprint using modern .NET 8.

## Tech Stack

- **Framework:** .NET 8.0 (Windows)
- **UI:** Windows Forms (WinForms)
- **Language:** C# 12
- **Platform:** Windows (x64)

## Prerequisites

- **OS:** Windows 10 / Windows 11
- **Runtime:** [.NET 8.0 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (or [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build from source)

## Getting Started

### 1. Clone the repository

```bash
git clone https://github.com/OwlUniversal/WallhavenTray.git
cd WallhavenTray
```

### 2. Build and Run

#### Using .NET CLI:
```bash
# Restore dependencies
dotnet restore

# Run in debug mode
dotnet run

# Build a self-contained / single-file release executable
dotnet publish -c Release -r win-x64 --self-contained false
```

#### Using Visual Studio:
1. Open `WallhavenTray.csproj` (or solution file) in Visual Studio 2022.
2. Select **Release** or **Debug** with target `win-x64`.
3. Press `F5` to build and run.

## Project Structure

```text
WallhavenTray/
├── WallhavenTray.csproj      # Project configuration & target frameworks
├── Program.cs                  # Application entry point & tray lifecycle
├── Form1.cs                    # Main form logic and Wallhaven API interactions
└── Form1.Designer.cs           # Designer-generated UI components
```

## License

This project is licensed under the [MIT License](LICENSE) - see the LICENSE file for details.