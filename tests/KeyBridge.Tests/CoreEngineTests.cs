using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using KeyBridge.Models;
using KeyBridge.Services;
using Xunit;

namespace KeyBridge.Tests;

public class CoreEngineTests
{
    [Fact]
    public void ReportMapDescriptor_HasExpectedCollectionsAndLength()
    {
        var map = HidKeymap.ReportMapDescriptor;
        Assert.Equal(104, map.Length);

        int starts = 0, ends = 0;
        for (int i = 0; i < map.Length; i++)
        {
            if (i + 1 < map.Length && map[i] == 0xA1 && map[i + 1] == 0x01) starts++;
            if (map[i] == 0xC0) ends++;
        }
        Assert.Equal(2, starts);
        Assert.Equal(2, ends);
    }

    [Fact]
    public void ShortcutHelper_ParsesAndNormalizesChords()
    {
        Assert.True(ShortcutHelper.TryParse("control + alt + i", out var chord));
        Assert.Equal("Ctrl + Alt + I", chord.ToDisplayString());
        Assert.True(ShortcutHelper.TryParse("F9", out var fnChord));
        Assert.Equal("F9", fnChord.ToDisplayString());
        Assert.False(ShortcutHelper.TryParse("A", out _));
        Assert.NotNull(ShortcutHelper.GetSystemShortcutWarning(new KeyChord(false, true, false, false, 0x09))); // Alt + Tab
    }

    [Fact]
    public void HidKeymap_EncodesAsciiAndModifiers()
    {
        Assert.True(HidKeymap.TryEncodeAscii('A', out byte modA, out byte usageA));
        Assert.Equal(0x02, modA);
        Assert.Equal(0x04, usageA);

        Assert.True(HidKeymap.TryEncodeAscii(' ', out byte modSp, out byte usageSp));
        Assert.Equal(0x00, modSp);
        Assert.Equal(0x2C, usageSp);

        Assert.Equal((byte)0x01, HidKeymap.ConsumerBitByVk[0xAF]); // Volume Up

        // All printable US ASCII characters 0x20..0x7E plus \n and \t must encode cleanly.
        for (int c = 0x20; c <= 0x7E; c++)
        {
            Assert.True(HidKeymap.TryEncodeAscii((char)c, out _, out byte u), $"Missing ASCII char 0x{c:X2} '{(char)c}'");
            Assert.NotEqual(0, u);
        }
        Assert.True(HidKeymap.TryEncodeAscii('\n', out _, out _));
        Assert.True(HidKeymap.TryEncodeAscii('\t', out _, out _));
    }

    [Fact]
    public async Task ClipboardBridgeService_EnforcesTokenAndSyncsText()
    {
        var logDir = Path.Combine(Path.GetTempPath(), "KeyBridgeTest_" + Guid.NewGuid().ToString("N"));
        var logger = new DiagnosticLogger(logDir);
        string currentClipboard = "initial-windows-text";

        using var bridge = new ClipboardBridgeService(
            logger,
            () => currentClipboard,
            val => currentClipboard = val);

        const int testPort = 52891;
        const string token = "secret-token-123";
        bridge.ConfigureLanBridge(true, testPort, token);
        Assert.True(bridge.IsLanBridgeRunning);

        using var http = new HttpClient();
        var unauth = await http.GetAsync($"http://127.0.0.1:{testPort}/clipboard");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var reqGet = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{testPort}/clipboard");
        reqGet.Headers.Add("X-KeyBridge-Token", token);
        var respGet = await http.SendAsync(reqGet);
        Assert.Equal(HttpStatusCode.OK, respGet.StatusCode);
        Assert.Equal("initial-windows-text", await respGet.Content.ReadAsStringAsync());

        var reqPost = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{testPort}/clipboard")
        {
            Content = new StringContent("copied-from-ipad", Encoding.UTF8, "text/plain")
        };
        reqPost.Headers.Add("X-KeyBridge-Token", token);
        var respPost = await http.SendAsync(reqPost);
        Assert.Equal(HttpStatusCode.OK, respPost.StatusCode);
        Assert.Equal("copied-from-ipad", currentClipboard);

        bridge.ConfigureLanBridge(false, testPort, token);
        Assert.False(bridge.IsLanBridgeRunning);
        try { Directory.Delete(logDir, true); } catch { }
    }

    [Fact]
    public void DeviceManager_EnforcesMvpLimitAndShortcutConflicts()
    {
        var store = new SettingsStore();
        var backup = File.Exists(store.ConfigFilePath) ? File.ReadAllText(store.ConfigFilePath) : null;
        try
        {
            if (File.Exists(store.ConfigFilePath)) File.Delete(store.ConfigFilePath);
            var mgr = new DeviceManager(store);

            var d1 = mgr.AddOrUpdateDevice("Personal iPad", "bt-1", "11:22:33:44:55:66", DeviceIconKind.Tablet, null, true);
            var d2 = mgr.AddOrUpdateDevice("Work iPad", "bt-2", "22:33:44:55:66:77", DeviceIconKind.Tablet, null, true);
            var d3 = mgr.AddOrUpdateDevice("Travel Tablet", "bt-3", "33:44:55:66:77:88", DeviceIconKind.Tablet, null, false);

            Assert.Equal("Ctrl + Alt + 1", d1.Shortcut);
            Assert.Equal("Ctrl + Alt + 2", d2.Shortcut);
            Assert.Equal("Ctrl + Alt + 3", d3.Shortcut);
            Assert.False(mgr.CanAddDevice);

            Assert.Throws<InvalidOperationException>(() =>
                mgr.AddOrUpdateDevice("Fourth", "bt-4", "44:55:66:77:88:99", DeviceIconKind.Other, null, false));

            // Global & device conflict checks
            Assert.NotNull(mgr.FindShortcutConflict("Ctrl + Alt + I"));
            Assert.NotNull(mgr.FindShortcutConflict("Ctrl + Alt + N"));
            Assert.NotNull(mgr.FindShortcutConflict("Ctrl + Alt + P"));
            Assert.NotNull(mgr.FindShortcutConflict("Ctrl + Alt + K"));
            Assert.Null(mgr.FindShortcutConflict("Ctrl + Alt + I", ignoreGlobalAction: "toggle"));
            Assert.NotNull(mgr.FindShortcutConflict("Ctrl + Alt + 1", ignoreDeviceId: d2.Id));
            Assert.Null(mgr.FindShortcutConflict("Ctrl + Alt + 1", ignoreDeviceId: d1.Id));

            // Active state & disconnect handling
            mgr.SetActiveDevice(d1.Id);
            Assert.True(mgr.FindById(d1.Id)!.IsActive);
            Assert.Equal(DeviceConnectionStatus.Active, mgr.FindById(d1.Id)!.ConnectionStatus);

            mgr.UpdateConnectionStatus("bt-1", DeviceConnectionStatus.Disconnected);
            Assert.False(mgr.FindById(d1.Id)!.IsActive);
            Assert.Equal(DeviceConnectionStatus.Disconnected, mgr.FindById(d1.Id)!.ConnectionStatus);
        }
        finally
        {
            if (backup != null) File.WriteAllText(store.ConfigFilePath, backup);
            else if (File.Exists(store.ConfigFilePath)) File.Delete(store.ConfigFilePath);
        }
    }
}
