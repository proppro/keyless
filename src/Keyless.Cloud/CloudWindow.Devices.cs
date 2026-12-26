using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Keyless.App.Audio;
using Keyless.Core;

namespace Keyless.App;

public partial class CloudWindow
{
    private bool _selectingDevice;
    private IAudioInput? _testInput;
    private readonly DispatcherTimer _meterTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private long _meterSince;

    private void RefreshDevices(object? sender, EventArgs e)
    {
        if (_selectingDevice) return;
        if (sender == AudioOptions.Devices && AudioOptions.Devices.Template.FindName("PART_Popup", AudioOptions.Devices) is System.Windows.Controls.Primitives.Popup popup)
            AnimatePopup(popup, EventArgs.Empty);
        _selectingDevice = true;
        try
        {
            var list = MicDevice.Available();
            if (list.All(x => x.Id != _prefs.Device))
                list.Add(new MicDevice(_prefs.Device, "已选麦克风不可用，请重新选择", -2));
            AudioOptions.Devices.ItemsSource = list;
            AudioOptions.Devices.SelectedItem = list.First(x => x.Id == _prefs.Device);
        }
        finally { _selectingDevice = false; }
    }

    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingDevice || AudioOptions.Devices.SelectedItem is not MicDevice device || device.Id == _prefs.Device) return;
        StopTest();
        if (SavePreferences(_prefs with { Device = device.Id }) is { } error)
        {
            Notify(error);
            RefreshDevices(null, EventArgs.Empty);
        }
    }

    private void SelectTrigger(object sender, RoutedEventArgs e)
    {
        var key = sender == AudioOptions.Bind1 ? DictationKey.F8 : sender == AudioOptions.Bind2 ? DictationKey.Mouse4
            : sender == AudioOptions.Bind3 ? DictationKey.Mouse5 : DictationKey.RightControl;
        if (Busy) { SyncOptions(); return; }
        Notify(SavePreferences(_prefs with { CloudKey = key }) ?? "");
    }

    private void SyncTrigger()
    {
        _control.SetTrigger(_prefs.CloudKey);
        TriggerName.Text = _prefs.CloudKey switch
        {
            DictationKey.F8 => "F8",
            DictationKey.Mouse4 => "侧键 4",
            DictationKey.Mouse5 => "侧键 5",
            _ => "右 Ctrl"
        };
        if (OptionsHost.Child != null) Options.CommandHint.Text = TriggerName.Text + " + 空格";
        if (DeviceSection.Child == null) return;
        var buttons = new[] { AudioOptions.Bind0, AudioOptions.Bind1, AudioOptions.Bind2, AudioOptions.Bind3 };
        var chosen = buttons[(int)_prefs.CloudKey];
        chosen.IsChecked = true;
    }

    private void PrepareClick(object sender, RoutedEventArgs e) =>
        Notify(SavePreferences(_prefs with { PrepareInput = AudioOptions.PrepareOption.IsChecked == true }) ?? "");

    private void TestMicClick(object sender, RoutedEventArgs e)
    {
        if (_testInput != null) { StopTest(); return; }
        if (Busy) return;
        try
        {
            _testInput = _input();
            _testInput.Start();
            _meterSince = Environment.TickCount64;
            AudioOptions.TestMic.Content = "停止试音";
            AudioOptions.TestMeter.Visibility = Visibility.Visible;
            _meterTimer.Start();
        }
        catch (Exception)
        {
            StopTest();
            Notify("无法试音，请检查麦克风和系统权限。");
        }
    }

    private void MeterTick(object? sender, EventArgs e)
    {
        if (_testInput == null || _testInput.CaptureEnded || Environment.TickCount64 - _meterSince >= 5000)
        {
            StopTest();
            return;
        }
        AudioOptions.TestMeter.Value = _testInput.Level;
    }

    private void StopTest()
    {
        if (_testInput == null) return;
        _meterTimer.Stop();
        var input = _testInput;
        _testInput = null;
        AudioOptions.TestMic.Content = "本机试音";
        AudioOptions.TestMeter.Visibility = Visibility.Collapsed;
        AudioOptions.TestMeter.Value = 0;
        try { input.Dispose(); }
        catch (Exception) { Notify("麦克风未正常关闭，请重启。"); }
    }
}
