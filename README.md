# KeyBridge

KeyBridge is a native Windows 11 desktop application that turns your Windows laptop into a standard **Bluetooth Low Energy HID (HOGP `0x1812`) keyboard** for iPadOS and other BLE-capable devices, allowing you to switch keyboard focus seamlessly using customizable global shortcuts.

## Features

- **Bluetooth HID over GATT (`0x1812`) Peripheral:** Emulates a standard USB HID 1.11 keyboard (with 6KRO, modifiers, function keys, and Consumer Control multimedia keys) + Battery Service (`0x180F`) natively via Windows WinRT `GattServiceProvider` — no custom kernel driver or iPad app required.
- **Global Low-Level Keyboard Hook (`WH_KEYBOARD_LL`):** Intercepts switching shortcuts even while typing onto the iPad, prevents shortcut leakage, and releases held keys symmetrically to avoid stuck modifiers.
- **Multi-Device Management:** Save up to 3 paired devices with custom names, icons, per-device shortcuts, auto-reconnect, and multimedia/function-key forwarding toggles.
- **Customizable Shortcuts:** Interactive shortcut recorder with keycap preview, conflict detection, and system-shortcut warnings for every action:
  - Toggle Laptop ↔ Last Device (`Ctrl + Alt + I`)
  - Switch to Laptop (`Ctrl + Alt + 0`)
  - Cycle Next Connected Device (`Ctrl + Alt + N`)
  - Pause / Resume Sharing (`Ctrl + Alt + P`)
  - Open KeyBridge Window (`Ctrl + Alt + K`)
  - Paste Windows Clipboard to Active Device (`Ctrl + Alt + V`)
  - Direct per-device shortcuts (`Ctrl + Alt + 1..3`)
- **Copy & Paste Support:**
  - **Offline Bluetooth HID Paste (`Ctrl + Alt + V`):** Types plain text from the Windows clipboard directly into the active iPad field over Bluetooth HID.
  - **Two-Way Wi-Fi Clipboard Bridge (opt-in):** Optional token-authenticated local HTTP endpoint (`GET`/`POST /clipboard`) for syncing iPad ↔ Windows clipboards via Apple Shortcuts.
- **System Tray & Startup Integration:** Runs silently in the Windows notification area; closing the window hides to tray and exits cleanly via the tray menu.

## Repository Structure

- `src/KeyBridge/` — Native C# / .NET 8 WPF application (`net8.0-windows10.0.22621.0`)
- `tests/KeyBridge.Tests/` — xUnit test suite for keymap, shortcut parsing, device management, and clipboard bridge
- `spike/` — Phase 0 Python/WinRT BLE HOGP feasibility prototype
- `install.ps1` — Publishes KeyBridge to `%LocalAppData%\Programs\KeyBridge`, creates a Start Menu shortcut, and registers Windows startup

## Requirements

- Windows 11 with a Bluetooth adapter supporting **BLE Peripheral Role** (`BluetoothAdapter.IsPeripheralRoleSupported == true`)
- .NET 8 SDK (`8.0.x`) and Windows 10/11 SDK targeting (`net8.0-windows10.0.22621.0`)

## Build, Test & Install

```powershell
# Run unit tests
dotnet test tests\KeyBridge.Tests\KeyBridge.Tests.csproj -c Release

# Publish and install to Start Menu + Windows Startup
powershell -ExecutionPolicy Bypass -File .\install.ps1
```
