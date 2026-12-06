import asyncio
import ctypes
from ctypes import wintypes
import sys
import threading
import uuid
from winrt.windows.devices.bluetooth import BluetoothAdapter, BluetoothLEDevice
from winrt.windows.devices.bluetooth.genericattributeprofile import (
    GattCharacteristicProperties,
    GattLocalCharacteristicParameters,
    GattLocalDescriptorParameters,
    GattProtectionLevel,
    GattServiceProvider,
    GattServiceProviderAdvertisingParameters,
    GattServiceUuids,
)
from winrt.windows.storage.streams import DataReader, DataWriter


def sig_uuid(short_id: int) -> uuid.UUID:
    return uuid.UUID(f"{short_id:08x}-0000-1000-8000-00805f9b34fb")


UUID_HID_INFO = sig_uuid(0x2A4A)
UUID_REPORT_MAP = sig_uuid(0x2A4B)
UUID_HID_CONTROL_POINT = sig_uuid(0x2A4C)
UUID_REPORT = sig_uuid(0x2A4D)
UUID_PROTOCOL_MODE = sig_uuid(0x2A4E)
UUID_BOOT_KBD_INPUT = sig_uuid(0x2A22)
UUID_BOOT_KBD_OUTPUT = sig_uuid(0x2A32)
UUID_REPORT_REF = sig_uuid(0x2908)
UUID_BATTERY_LEVEL = sig_uuid(0x2A19)

# Standard USB HID 1.11 Keyboard Report Descriptor (63 bytes)
KEYBOARD_REPORT_MAP = bytes([
    0x05, 0x01,  # Usage Page (Generic Desktop Ctrls)
    0x09, 0x06,  # Usage (Keyboard)
    0xA1, 0x01,  # Collection (Application)
    0x05, 0x07,  #   Usage Page (Kbrd/Keypad)
    0x19, 0xE0,  #   Usage Minimum (0xE0)
    0x29, 0xE7,  #   Usage Maximum (0xE7)
    0x15, 0x00,  #   Logical Minimum (0)
    0x25, 0x01,  #   Logical Maximum (1)
    0x75, 0x01,  #   Report Size (1)
    0x95, 0x08,  #   Report Count (8)
    0x81, 0x02,  #   Input (Data,Var,Abs)
    0x95, 0x01,  #   Report Count (1)
    0x75, 0x08,  #   Report Size (8)
    0x81, 0x01,  #   Input (Const,Array,Abs)
    0x95, 0x05,  #   Report Count (5)
    0x75, 0x01,  #   Report Size (1)
    0x05, 0x08,  #   Usage Page (LEDs)
    0x19, 0x01,  #   Usage Minimum (Num Lock)
    0x29, 0x05,  #   Usage Maximum (Kana)
    0x91, 0x02,  #   Output (Data,Var,Abs)
    0x95, 0x01,  #   Report Count (1)
    0x75, 0x03,  #   Report Size (3)
    0x91, 0x01,  #   Output (Const,Array,Abs)
    0x95, 0x06,  #   Report Count (6)
    0x75, 0x08,  #   Report Size (8)
    0x15, 0x00,  #   Logical Minimum (0)
    0x25, 0x65,  #   Logical Maximum (101)
    0x05, 0x07,  #   Usage Page (Kbrd/Keypad)
    0x19, 0x00,  #   Usage Minimum (0x00)
    0x29, 0x65,  #   Usage Maximum (0x65)
    0x81, 0x00,  #   Input (Data,Array,Abs)
    0xC0,        # End Collection
])


def to_ibuffer(data: bytes):
    writer = DataWriter()
    writer.write_bytes(data)
    return writer.detach_buffer()


def from_ibuffer(buf) -> bytes:
    if buf is None or buf.length == 0:
        return b""
    reader = DataReader.from_buffer(buf)
    arr = bytearray(buf.length)
    reader.read_bytes(arr)
    return bytes(arr)


CHAR_TO_HID = {}
for i, ch in enumerate("abcdefghijklmnopqrstuvwxyz"):
    CHAR_TO_HID[ch] = (0x00, 0x04 + i)
    CHAR_TO_HID[ch.upper()] = (0x02, 0x04 + i)
for i, ch in enumerate("123456789"):
    CHAR_TO_HID[ch] = (0x00, 0x1E + i)
CHAR_TO_HID["0"] = (0x00, 0x27)
CHAR_TO_HID["\n"] = (0x00, 0x28)
CHAR_TO_HID[" "] = (0x00, 0x2C)
CHAR_TO_HID["-"] = (0x00, 0x2D)
CHAR_TO_HID["_"] = (0x02, 0x2D)
CHAR_TO_HID["="] = (0x00, 0x2E)
CHAR_TO_HID["+"] = (0x02, 0x2E)
CHAR_TO_HID["!"] = (0x02, 0x1E)
CHAR_TO_HID["."] = (0x00, 0x37)
CHAR_TO_HID[","] = (0x00, 0x36)
CHAR_TO_HID["/"] = (0x00, 0x38)
CHAR_TO_HID["?"] = (0x02, 0x38)
CHAR_TO_HID[":"] = (0x02, 0x33)


# Windows Virtual-Key (VK) -> HID Usage ID (Page 0x07) for live keyboard test
VK_TO_HID_MOD = {
    0xA2: 0x01,  # VK_LCONTROL -> Left Ctrl
    0xA0: 0x02,  # VK_LSHIFT -> Left Shift
    0xA4: 0x04,  # VK_LMENU -> Left Alt (Option)
    0x5B: 0x08,  # VK_LWIN -> Left GUI (Cmd)
    0xA3: 0x10,  # VK_RCONTROL -> Right Ctrl
    0xA1: 0x20,  # VK_RSHIFT -> Right Shift
    0xA5: 0x40,  # VK_RMENU -> Right Alt (Option)
    0x5C: 0x80,  # VK_RWIN -> Right GUI (Cmd)
}

VK_TO_HID_KEY = {
    **{0x41 + i: 0x04 + i for i in range(26)},  # A-Z
    **{0x31 + i: 0x1E + i for i in range(9)},   # 1-9
    0x30: 0x27,  # 0
    0x0D: 0x28,  # Enter
    0x1B: 0x29,  # Escape
    0x08: 0x2A,  # Backspace
    0x09: 0x2B,  # Tab
    0x20: 0x2C,  # Space
    0xBD: 0x2D,  # - _
    0xBB: 0x2E,  # = +
    0xDB: 0x2F,  # [ {
    0xDD: 0x30,  # ] }
    0xDC: 0x31,  # \ |
    0xBA: 0x33,  # ; :
    0xDE: 0x34,  # ' "
    0xC0: 0x35,  # ` ~
    0xBC: 0x36,  # , <
    0xBE: 0x37,  # . >
    0xBF: 0x38,  # / ?
    0x14: 0x39,  # Caps Lock
    **{0x70 + i: 0x3A + i for i in range(12)},  # F1-F12
    0x2C: 0x46,  # PrintScreen
    0x2D: 0x49,  # Insert
    0x24: 0x4A,  # Home
    0x21: 0x4B,  # PageUp
    0x2E: 0x4C,  # Delete
    0x23: 0x4D,  # End
    0x22: 0x4E,  # PageDown
    0x27: 0x4F,  # RightArrow
    0x25: 0x50,  # LeftArrow
    0x28: 0x51,  # DownArrow
    0x26: 0x52,  # UpArrow
}


class KBDLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [
        ("vkCode", wintypes.DWORD),
        ("scanCode", wintypes.DWORD),
        ("flags", wintypes.DWORD),
        ("time", wintypes.DWORD),
        ("dwExtraInfo", ctypes.c_size_t),
    ]


class BleHidKeyboardPoc:
    def __init__(self, loop: asyncio.AbstractEventLoop):
        self.loop = loop
        self.hid_provider = None
        self.bat_provider = None
        self.input_report_char = None
        self.boot_input_char = None
        self.protocol_mode = bytearray([0x01])
        self.last_input_report = bytes(8)
        self.last_output_report = bytes(1)
        self.selected_device_id: str | None = None
        self.device_names: dict[str, str] = {}

    def _schedule_coro(self, coro):
        asyncio.run_coroutine_threadsafe(coro, self.loop)

    async def _resolve_device_name(self, device_id: str) -> str:
        if device_id in self.device_names:
            return self.device_names[device_id]
        try:
            dev = await BluetoothLEDevice.from_id_async(device_id)
            name = dev.name if dev and dev.name else device_id
        except Exception:
            name = device_id
        self.device_names[device_id] = name
        return name

    def _attach_read_handler(self, char, name: str, data_fn):
        def on_read(sender, args):
            deferral = args.get_deferral()
            async def handle():
                try:
                    req = await args.get_request_async()
                    payload = data_fn()
                    print(f"[GATT READ ] {name} -> {payload.hex(' ')} ({len(payload)}B)")
                    req.respond_with_value(to_ibuffer(payload))
                except Exception as exc:
                    print(f"[GATT READ ERR] {name}: {exc!r}")
                finally:
                    deferral.complete()
            self._schedule_coro(handle())
        char.add_read_requested(on_read)

    def _attach_write_handler(self, char, name: str, on_data_fn):
        def on_write(sender, args):
            deferral = args.get_deferral()
            async def handle():
                try:
                    req = await args.get_request_async()
                    data = from_ibuffer(req.value)
                    print(f"[GATT WRITE] {name} <- {data.hex(' ')} (opt={req.option})")
                    on_data_fn(data)
                    if req.option == 0:
                        req.respond()
                except Exception as exc:
                    print(f"[GATT WRITE ERR] {name}: {exc!r}")
                finally:
                    deferral.complete()
            self._schedule_coro(handle())
        char.add_write_requested(on_write)

    async def _log_subscribers(self, label: str, char):
        clients = list(char.subscribed_clients)
        parts = []
        for idx, c in enumerate(clients):
            did = c.session.device_id.id
            dname = await self._resolve_device_name(did)
            parts.append(f"[{idx}] {dname} ({did})")
        print(f"[SUBSCRIBED] {label} count={len(clients)}: " + ("; ".join(parts) if parts else "none"))

    async def start(self):
        adapter = await BluetoothAdapter.get_default_async()
        if adapter is None:
            raise RuntimeError("No Bluetooth adapter found.")
        print(f"Adapter: {adapter.device_id}")
        print(f"Address: {adapter.bluetooth_address:012X} | LE={adapter.is_low_energy_supported} | Peripheral={adapter.is_peripheral_role_supported}")
        if not adapter.is_peripheral_role_supported:
            raise RuntimeError("Bluetooth adapter does not support BLE Peripheral role.")

        hid_res = await GattServiceProvider.create_async(GattServiceUuids.human_interface_device)
        if hid_res.error != 0:
            raise RuntimeError(f"GattServiceProvider.create_async(0x1812) failed: {hid_res.error}")
        self.hid_provider = hid_res.service_provider
        svc = self.hid_provider.service
        self.hid_provider.add_advertisement_status_changed(
            lambda s, a: print(f"[HID ADV] status={a.status} error={a.error}")
        )

        # HID Information (0x2A4A)
        p_info = GattLocalCharacteristicParameters()
        p_info.characteristic_properties = GattCharacteristicProperties.READ
        p_info.read_protection_level = GattProtectionLevel.PLAIN
        r = await svc.create_characteristic_async(UUID_HID_INFO, p_info)
        self._attach_read_handler(r.characteristic, "HID Info (2A4A)", lambda: bytes([0x11, 0x01, 0x00, 0x03]))

        # Protocol Mode (0x2A4E)
        p_proto = GattLocalCharacteristicParameters()
        p_proto.characteristic_properties = GattCharacteristicProperties.READ | GattCharacteristicProperties.WRITE_WITHOUT_RESPONSE
        p_proto.read_protection_level = GattProtectionLevel.PLAIN
        p_proto.write_protection_level = GattProtectionLevel.PLAIN
        r = await svc.create_characteristic_async(UUID_PROTOCOL_MODE, p_proto)
        self._attach_read_handler(r.characteristic, "Protocol Mode (2A4E)", lambda: bytes(self.protocol_mode))
        self._attach_write_handler(
            r.characteristic,
            "Protocol Mode (2A4E)",
            lambda d: self.protocol_mode.__setitem__(0, d[0]) if d else None,
        )

        # HID Control Point (0x2A4C)
        p_ctrl = GattLocalCharacteristicParameters()
        p_ctrl.characteristic_properties = GattCharacteristicProperties.WRITE_WITHOUT_RESPONSE
        p_ctrl.write_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_HID_CONTROL_POINT, p_ctrl)
        self._attach_write_handler(r.characteristic, "HID Control Point (2A4C)", lambda d: None)

        # Report Map (0x2A4B)
        p_map = GattLocalCharacteristicParameters()
        p_map.characteristic_properties = GattCharacteristicProperties.READ
        p_map.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_REPORT_MAP, p_map)
        self._attach_read_handler(r.characteristic, "Report Map (2A4B)", lambda: KEYBOARD_REPORT_MAP)

        # Boot Keyboard Input Report (0x2A22)
        p_boot_in = GattLocalCharacteristicParameters()
        p_boot_in.characteristic_properties = GattCharacteristicProperties.READ | GattCharacteristicProperties.NOTIFY
        p_boot_in.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_BOOT_KBD_INPUT, p_boot_in)
        self.boot_input_char = r.characteristic
        self._attach_read_handler(self.boot_input_char, "Boot Kbd Input (2A22)", lambda: self.last_input_report)
        self.boot_input_char.add_subscribed_clients_changed(
            lambda s, a: self._schedule_coro(self._log_subscribers("Boot Input (2A22)", s))
        )

        # Boot Keyboard Output Report (0x2A32)
        p_boot_out = GattLocalCharacteristicParameters()
        p_boot_out.characteristic_properties = (
            GattCharacteristicProperties.READ
            | GattCharacteristicProperties.WRITE
            | GattCharacteristicProperties.WRITE_WITHOUT_RESPONSE
        )
        p_boot_out.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        p_boot_out.write_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_BOOT_KBD_OUTPUT, p_boot_out)
        self._attach_read_handler(r.characteristic, "Boot Kbd Output (2A32)", lambda: self.last_output_report)
        self._attach_write_handler(r.characteristic, "Boot Kbd Output (2A32)", lambda d: None)

        # Input Report (0x2A4D)
        p_rep_in = GattLocalCharacteristicParameters()
        p_rep_in.characteristic_properties = GattCharacteristicProperties.READ | GattCharacteristicProperties.NOTIFY
        p_rep_in.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_REPORT, p_rep_in)
        self.input_report_char = r.characteristic
        self._attach_read_handler(self.input_report_char, "Input Report (2A4D)", lambda: self.last_input_report)
        self.input_report_char.add_subscribed_clients_changed(
            lambda s, a: self._schedule_coro(self._log_subscribers("Input Report (2A4D)", s))
        )
        d_in = GattLocalDescriptorParameters()
        d_in.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        d_in.static_value = to_ibuffer(bytes([0x00, 0x01]))
        await self.input_report_char.create_descriptor_async(UUID_REPORT_REF, d_in)

        # Output Report (0x2A4D)
        p_rep_out = GattLocalCharacteristicParameters()
        p_rep_out.characteristic_properties = (
            GattCharacteristicProperties.READ
            | GattCharacteristicProperties.WRITE
            | GattCharacteristicProperties.WRITE_WITHOUT_RESPONSE
        )
        p_rep_out.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        p_rep_out.write_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        r = await svc.create_characteristic_async(UUID_REPORT, p_rep_out)
        self._attach_read_handler(r.characteristic, "Output Report (2A4D)", lambda: self.last_output_report)
        self._attach_write_handler(
            r.characteristic,
            "Output Report (2A4D)",
            lambda d: setattr(self, "last_output_report", d[:1] if d else b"\x00"),
        )
        d_out = GattLocalDescriptorParameters()
        d_out.read_protection_level = GattProtectionLevel.ENCRYPTION_REQUIRED
        d_out.static_value = to_ibuffer(bytes([0x00, 0x02]))
        await r.characteristic.create_descriptor_async(UUID_REPORT_REF, d_out)

        # Battery Service (0x180F)
        bat_res = await GattServiceProvider.create_async(GattServiceUuids.battery)
        if bat_res.error == 0:
            self.bat_provider = bat_res.service_provider
            p_bat = GattLocalCharacteristicParameters()
            p_bat.characteristic_properties = GattCharacteristicProperties.READ | GattCharacteristicProperties.NOTIFY
            p_bat.read_protection_level = GattProtectionLevel.PLAIN
            rb = await self.bat_provider.service.create_characteristic_async(UUID_BATTERY_LEVEL, p_bat)
            self._attach_read_handler(rb.characteristic, "Battery Level (2A19)", lambda: bytes([100]))
            bat_adv = GattServiceProviderAdvertisingParameters()
            bat_adv.is_connectable = True
            bat_adv.is_discoverable = False
            self.bat_provider.start_advertising(bat_adv)

        hid_adv = GattServiceProviderAdvertisingParameters()
        hid_adv.is_connectable = True
        hid_adv.is_discoverable = True
        self.hid_provider.start_advertising(hid_adv)
        print("HOGP GATT server started and advertising 0x1812.")

    def _active_char(self):
        return self.boot_input_char if self.protocol_mode[0] == 0 else self.input_report_char

    async def send_raw_report(self, report: bytes, quiet: bool = False) -> bool:
        self.last_input_report = report
        target = self._active_char()
        clients = list(target.subscribed_clients)
        if not clients:
            if not quiet:
                print("[WARN] No subscribed clients yet.")
            return False

        buf = to_ibuffer(report)
        if self.selected_device_id is not None:
            matched = [c for c in clients if c.session.device_id.id == self.selected_device_id]
            if not matched:
                if not quiet:
                    print(f"[WARN] Selected device {self.selected_device_id} is not subscribed.")
                return False
            res = await target.notify_value_for_subscribed_client_async(buf, matched[0])
            if not quiet:
                print(f"[NOTIFY -> selected] {report.hex(' ')} status={res.status}")
            return True

        results = await target.notify_value_async(buf)
        if not quiet:
            print(f"[NOTIFY -> all({len(clients)})] {report.hex(' ')} statuses={[str(r.status) for r in results]}")
        return True

    async def send_report(self, modifier: int, keycode: int):
        return await self.send_raw_report(bytes([modifier, 0x00, keycode, 0x00, 0x00, 0x00, 0x00, 0x00]))

    async def send_text(self, text: str, delay: float = 0.03):
        for ch in text:
            if ch not in CHAR_TO_HID:
                print(f"[SKIP] Unsupported char in PoC: {ch!r}")
                continue
            mod, code = CHAR_TO_HID[ch]
            if not await self.send_report(mod, code):
                return
            await asyncio.sleep(delay)
            await self.send_report(0x00, 0x00)
            await asyncio.sleep(delay)

    async def list_clients(self):
        target = self._active_char()
        clients = list(target.subscribed_clients)
        if not clients:
            print("No subscribed clients.")
            return
        for idx, c in enumerate(clients):
            did = c.session.device_id.id
            dname = await self._resolve_device_name(did)
            mark = "*" if did == self.selected_device_id else " "
            print(f" {mark}[{idx}] {dname} | {did}")

    async def select_client(self, query: str):
        q = query.strip()
        if q.lower() == "all":
            self.selected_device_id = None
            print("Target set to ALL subscribed clients.")
            return
        clients = list(self._active_char().subscribed_clients)
        if not clients:
            print("No subscribed clients available to select.")
            return

        # Support index ("0", "[0]"), "[0] Name", or substring match ("iPad")
        first_tok = q.split()[0].strip("[]") if q else ""
        if first_tok.isdigit():
            idx = int(first_tok)
            if 0 <= idx < len(clients):
                did = clients[idx].session.device_id.id
                self.selected_device_id = did
                dname = await self._resolve_device_name(did)
                print(f"Target selected: [{idx}] {dname}")
                return
            print(f"Invalid client index {idx} (available: 0..{len(clients) - 1}).")
            return

        matches = []
        for idx, c in enumerate(clients):
            did = c.session.device_id.id
            dname = await self._resolve_device_name(did)
            if q.lower() in dname.lower() or q.lower() in did.lower():
                matches.append((idx, did, dname))

        if len(matches) == 1:
            idx, did, dname = matches[0]
            self.selected_device_id = did
            print(f"Target selected: [{idx}] {dname}")
        elif len(matches) > 1:
            print("Multiple matches, use index:")
            for idx, did, dname in matches:
                print(f"  [{idx}] {dname}")
        else:
            print(f"No subscribed client matching {q!r}. Run 'clients' to list.")

    def run_live_hook(self):
        """Forward local laptop keyboard to the selected BLE client until Ctrl+Alt+0."""
        user32 = ctypes.windll.user32
        kernel32 = ctypes.windll.kernel32

        WH_KEYBOARD_LL = 13
        WM_KEYDOWN = 0x0100
        WM_KEYUP = 0x0101
        WM_SYSKEYDOWN = 0x0104
        WM_SYSKEYUP = 0x0105
        WM_QUIT = 0x0012

        HOOKPROC = ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM)
        kernel32.GetModuleHandleW.argtypes = [wintypes.LPCWSTR]
        kernel32.GetModuleHandleW.restype = wintypes.HMODULE
        user32.SetWindowsHookExW.argtypes = [ctypes.c_int, HOOKPROC, wintypes.HINSTANCE, wintypes.DWORD]
        user32.SetWindowsHookExW.restype = wintypes.HHOOK
        user32.UnhookWindowsHookEx.argtypes = [wintypes.HHOOK]
        user32.UnhookWindowsHookEx.restype = wintypes.BOOL
        user32.CallNextHookEx.argtypes = [wintypes.HHOOK, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM]
        user32.CallNextHookEx.restype = ctypes.c_long
        user32.PostThreadMessageW.argtypes = [wintypes.DWORD, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        user32.PostThreadMessageW.restype = wintypes.BOOL

        held_mods = 0
        held_keys: list[int] = []
        stop_event = threading.Event()
        hook_thread_id = None

        def build_report() -> bytes:
            keys = (held_keys[:6] + [0] * 6)[:6]
            return bytes([held_mods, 0x00, *keys])

        def low_level_proc(nCode, wParam, lParam):
            nonlocal held_mods
            if nCode >= 0:
                kb = ctypes.cast(lParam, ctypes.POINTER(KBDLLHOOKSTRUCT)).contents
                vk = kb.vkCode
                is_down = wParam in (WM_KEYDOWN, WM_SYSKEYDOWN)
                is_up = wParam in (WM_KEYUP, WM_SYSKEYUP)

                # Exit shortcut: Ctrl + Alt + 0 (0x30)
                ctrl_held = bool(held_mods & 0x11)
                alt_held = bool(held_mods & 0x44)
                if is_down and vk == 0x30 and ctrl_held and alt_held:
                    stop_event.set()
                    user32.PostThreadMessageW(hook_thread_id, WM_QUIT, 0, 0)
                    return 1

                if vk in VK_TO_HID_MOD:
                    bit = VK_TO_HID_MOD[vk]
                    if is_down:
                        held_mods |= bit
                    elif is_up:
                        held_mods &= ~bit
                    self._schedule_coro(self.send_raw_report(build_report(), quiet=True))
                    return 1

                if vk in VK_TO_HID_KEY:
                    hid_code = VK_TO_HID_KEY[vk]
                    if is_down and hid_code not in held_keys:
                        held_keys.append(hid_code)
                    elif is_up and hid_code in held_keys:
                        held_keys.remove(hid_code)
                    self._schedule_coro(self.send_raw_report(build_report(), quiet=True))
                    return 1

                return 1
            return user32.CallNextHookEx(None, nCode, wParam, lParam)

        cb = HOOKPROC(low_level_proc)

        def hook_worker():
            nonlocal hook_thread_id
            hook_thread_id = kernel32.GetCurrentThreadId()
            hmod = kernel32.GetModuleHandleW(None)
            hhook = user32.SetWindowsHookExW(WH_KEYBOARD_LL, cb, hmod, 0)
            if not hhook:
                print(f"[ERR] SetWindowsHookExW failed: {ctypes.GetLastError()}")
                stop_event.set()
                return
            msg = wintypes.MSG()
            while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                user32.TranslateMessage(ctypes.byref(msg))
                user32.DispatchMessageW(ctypes.byref(msg))
            user32.UnhookWindowsHookEx(hhook)

        print("LIVE KEYBOARD MODE ACTIVE -> Typing now goes to BLE client. Press Ctrl+Alt+0 to return to laptop.")
        t = threading.Thread(target=hook_worker, daemon=True)
        t.start()
        stop_event.wait()
        t.join(timeout=1.0)
        # Release all held keys on the BLE client when exiting
        self._schedule_coro(self.send_raw_report(bytes(8), quiet=True))
        print("LIVE KEYBOARD MODE STOPPED -> Local laptop keyboard restored.")

    def stop(self):
        if self.hid_provider is not None:
            self.hid_provider.stop_advertising()
        if self.bat_provider is not None:
            self.bat_provider.stop_advertising()


async def interactive_loop(poc: BleHidKeyboardPoc):
    print("\nCommands:")
    print("  clients       - list subscribed BLE clients with device names")
    print("  select <i|name|all> - target a client by index, name (e.g. 'select iPad'), or all")
    print("  type <text>   - send text as HID keystrokes")
    print("  enter         - press Enter")
    print("  cmdspace      - press Cmd+Space (Spotlight on iPad)")
    print("  live          - forward real laptop keyboard to BLE client (Ctrl+Alt+0 exits)")
    print("  status        - show protocol mode & subscriber counts")
    print("  quit          - stop advertising and exit\n")

    loop = asyncio.get_running_loop()
    while True:
        line = await loop.run_in_executor(None, sys.stdin.readline)
        if not line:
            break
        cmd = line.rstrip("\r\n")
        if cmd in ("quit", "exit"):
            break
        elif cmd == "clients":
            await poc.list_clients()
        elif cmd.startswith("select "):
            await poc.select_client(cmd[7:].strip())
        elif cmd == "status":
            in_cnt = len(poc.input_report_char.subscribed_clients)
            boot_cnt = len(poc.boot_input_char.subscribed_clients)
            print(f"ProtocolMode={poc.protocol_mode[0]} | InputSubscribers={in_cnt} | BootSubscribers={boot_cnt} | Selected={poc.selected_device_id}")
        elif cmd == "enter":
            await poc.send_report(0x00, 0x28)
            await asyncio.sleep(0.03)
            await poc.send_report(0x00, 0x00)
        elif cmd == "cmdspace":
            await poc.send_report(0x08, 0x2C)
            await asyncio.sleep(0.05)
            await poc.send_report(0x00, 0x00)
        elif cmd.startswith("type "):
            await poc.send_text(cmd[5:])
        elif cmd == "live":
            await loop.run_in_executor(None, poc.run_live_hook)
        elif cmd:
            print("Unknown command.")


async def main():
    loop = asyncio.get_running_loop()
    poc = BleHidKeyboardPoc(loop)
    await poc.start()
    try:
        if "--smoke" in sys.argv:
            await asyncio.sleep(2.0)
            print("Smoke test completed.")
        else:
            await interactive_loop(poc)
    finally:
        poc.stop()


if __name__ == "__main__":
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        print("\nStopped.")
