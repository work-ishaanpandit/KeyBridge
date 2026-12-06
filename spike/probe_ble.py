import asyncio
from winrt.windows.devices.bluetooth import BluetoothAdapter
from winrt.windows.devices.bluetooth.genericattributeprofile import (
    GattServiceProvider,
    GattServiceUuids,
    GattServiceProviderAdvertisingParameters,
)
from winrt.windows.devices.bluetooth.advertisement import (
    BluetoothLEAdvertisementPublisher,
    BluetoothLEAdvertisementDataSection,
)
from winrt.windows.storage.streams import DataWriter


def make_buf(data: bytes):
    w = DataWriter()
    w.write_bytes(data)
    return w.detach_buffer()


async def main():
    adapter = await BluetoothAdapter.get_default_async()
    print("Adapter:", adapter.device_id)
    print("Address:", f"{adapter.bluetooth_address:012X}")
    print("Classic:", adapter.is_classic_supported)
    print("LE:", adapter.is_low_energy_supported)
    print("Peripheral:", adapter.is_peripheral_role_supported)
    print("Central:", adapter.is_central_role_supported)
    print("AdvOffload:", adapter.is_advertisement_offload_supported)
    print("ExtAdv:", adapter.is_extended_advertising_supported)

    res = await GattServiceProvider.create_async(GattServiceUuids.human_interface_device)
    print("HID CreateAsync:", res.error)
    sp = res.service_provider

    def on_status(sender, args):
        print("  [HID AdvStatusChanged]", args.status, "err:", args.error)

    sp.add_advertisement_status_changed(on_status)

    adv = GattServiceProviderAdvertisingParameters()
    adv.is_connectable = True
    adv.is_discoverable = True
    sp.start_advertising(adv)
    await asyncio.sleep(1.5)
    print("HID Adv status after 1.5s:", sp.advertisement_status)

    # Test BluetoothLEAdvertisementPublisher with Appearance 0x03C1 (section type 0x19)
    try:
        pub = BluetoothLEAdvertisementPublisher()
        pub.advertisement.data_sections.append(
            BluetoothLEAdvertisementDataSection(0x19, make_buf(bytes([0xC1, 0x03])))
        )
        pub.start()
        await asyncio.sleep(0.8)
        print("Publisher(0x19 Appearance) status:", pub.status)
        pub.stop()
    except Exception as e:
        print("Publisher(0x19 Appearance) exception:", repr(e))

    # Test BluetoothLEAdvertisementPublisher with LocalName
    try:
        pub2 = BluetoothLEAdvertisementPublisher()
        pub2.advertisement.local_name = "KeyBridge KB"
        pub2.start()
        await asyncio.sleep(0.8)
        print("Publisher(local_name) status:", pub2.status)
        pub2.stop()
    except Exception as e:
        print("Publisher(local_name) exception:", repr(e))

    sp.stop_advertising()
    await asyncio.sleep(0.3)


asyncio.run(main())
