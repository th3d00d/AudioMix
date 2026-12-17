using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioMix;

/// <summary>Ein Wiedergabegerät für die Auswahlfelder.</summary>
public sealed record AudioDevice(string Id, string Name, bool Available = true)
{
    public override string ToString() => Available ? Name : $"{Name} (not connected)";
}

/// <summary>
/// Keeps the volume of device 2 opposite to the volume of device 1 (device 1 is the "knob").
/// Without minimum volumes that is simply: device 2 = 100 % - device 1.
///
/// With minimum volumes, device 1 can't be turned below its minimum, and the usable range of
/// device 1 (minimum..100 %) is stretched over the full range of device 2 (100 %..minimum),
/// so the knob always sweeps the complete mix from "only device 2" to "only device 1",
/// while neither device ever drops below its own minimum.
///
/// Komplett ereignisgesteuert: Windows meldet jede Lautstärke-/Stummschalt-Änderung per Callback.
/// Ohne Änderung läuft hier kein Code (kein Polling, kein Dauer-Timer).
/// </summary>
public sealed class VolumeBalancer : IDisposable
{
    private const int ThrottleMs = 15;          // fasst schnelle Änderungen (Slider ziehen) zusammen
    private const int ReconnectDelayMs = 500;   // wartet, bis sich ein Gerätewechsel "beruhigt" hat
    private const float Tolerance = 0.005f;     // Abweichung < 0,5 % gilt als gleich

    // Kennung der eigenen Änderungen an Gerät 2.
    // Windows reicht sie in der Benachrichtigung zurück, so erkennen wir das "Echo" und ignorieren es.
    private static readonly Guid OwnContext = new("8f3c1c52-6f0a-4a3b-9c35-5a0d2e7b6e11");

    private readonly MMDeviceEnumerator _enumerator = new();
    private readonly MMDeviceNotificationClient _watcher;
    private readonly object _gate = new();      // schützt alle Felder unten
    private readonly System.Threading.Timer _syncTimer;
    private readonly System.Threading.Timer _reconnectTimer;
    private int _syncPending;

    private string? _idA, _idB;
    private bool _active, _syncMute, _disposed;
    private MMDevice? _devA, _devB;
    private AudioEndpointVolume? _volA, _volB;
    private bool _lastMuteA;
    private float _minA, _minB;   // minimum volumes as fraction 0..1 (see Apply)
    private float _lastTargetA = -1f, _lastReadBackA = -1f;
    private float _lastTargetB = -1f, _lastReadBackB = -1f;

    public string Status { get; private set; } = "Disabled";
    public event Action? StatusChanged;

    public VolumeBalancer()
    {
        _syncTimer = new System.Threading.Timer(_ => OnSyncTimer(), null, Timeout.Infinite, Timeout.Infinite);
        _reconnectTimer = new System.Threading.Timer(_ => OnReconnectTimer(), null, Timeout.Infinite, Timeout.Infinite);

        // Meldet, wenn Geräte ein-/ausgesteckt werden (z. B. Bluetooth-Kopfhörer, die erst nach dem Start verbinden).
        // false = Events direkt auf dem Windows-Thread statt über den UI-Thread. Unser Handler startet
        // ohnehin nur einen Timer, sollte unkritisch sein.
        _watcher = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _watcher.DeviceStateChanged += (_, e) => OnDeviceEvent(e.DeviceId);
        _watcher.DeviceAdded += (_, e) => OnDeviceEvent(e.DeviceId);
        _watcher.DeviceRemoved += (_, e) => OnDeviceEvent(e.DeviceId);
    }

    /// <summary>Alle aktuell aktiven Wiedergabegeräte (für die Auswahlfelder).</summary>
    public static List<AudioDevice> GetPlaybackDevices()
    {
        var list = new List<AudioDevice>();
        using var enumerator = new MMDeviceEnumerator();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try { list.Add(new AudioDevice(device.ID, device.FriendlyName)); }
            finally { device.Dispose(); }
        }
        list.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.CurrentCultureIgnoreCase));
        return list;
    }

    /// <summary>Übernimmt die Einstellungen (verbindet bzw. trennt die Geräte).</summary>
    public void Apply(AppSettings settings)
    {
        lock (_gate)
        {
            if (_disposed) return;

            // If only the minimum volumes changed (e.g. while clicking through the spin boxes),
            // there is no need to reconnect: just recalculate. A reconnect would also reset
            // the mute state of device 2 every time.
            bool onlyMinimumsChanged = _volA is not null && _volB is not null
                && _active == settings.Enabled
                && _syncMute == settings.SyncMute
                && _idA == settings.DeviceAId
                && _idB == settings.DeviceBId;

            _minA = ToFraction(settings.EffectiveMinVolumeAPercent);
            _minB = ToFraction(settings.EffectiveMinVolumeBPercent);

            if (onlyMinimumsChanged)
            {
                Sync();
                return;
            }

            _active = settings.Enabled;
            _idA = settings.DeviceAId;
            _idB = settings.DeviceBId;
            _syncMute = settings.SyncMute;
            Reconnect();
        }
    }

    // ---------------------------------------------------------------- Verbinden / Trennen

    private void Reconnect()   // nur unter lock aufrufen
    {
        Disconnect();

        if (!_active) { SetStatus("Disabled"); return; }
        if (string.IsNullOrEmpty(_idA) || string.IsNullOrEmpty(_idB) || _idA == _idB)
        {
            SetStatus("Please select two different devices");
            return;
        }

        try
        {
            _devA = _enumerator.GetDevice(_idA);
            _devB = _enumerator.GetDevice(_idB);

            if (_devA.State != DeviceState.Active || _devB.State != DeviceState.Active)
            {
                Disconnect();
                SetStatus("Waiting for devices…");
                return;
            }

            _volA = _devA.AudioEndpointVolume;
            _volB = _devB.AudioEndpointVolume;
            // All changes we make to either device carry our marker (device 1 is corrected too
            // when it is turned below its minimum).
            _volA.NotificationGuid = OwnContext;
            _volB.NotificationGuid = OwnContext;

            _volA.OnVolumeNotification += HandleVolumeNotification;
            _volB.OnVolumeNotification += HandleVolumeNotification;

            _lastMuteA = _volA.Mute;
            if (_syncMute) _volB.Mute = _lastMuteA;   // Startzustand angleichen
            Sync();

            SetStatus("Active – device 2 is now following device 1");
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            Disconnect();
            SetStatus("Waiting for devices…");
        }
    }

    private void Disconnect()   // nur unter lock aufrufen
    {
        if (_volA is not null) _volA.OnVolumeNotification -= HandleVolumeNotification;
        if (_volB is not null) _volB.OnVolumeNotification -= HandleVolumeNotification;
        _volA = _volB = null;

        // MMDevice.Dispose gibt auch das Endpoint-Volume-Objekt frei und meldet den Callback bei Windows ab.
        SafeDispose(_devA);
        SafeDispose(_devB);
        _devA = _devB = null;

        _lastTargetA = _lastReadBackA = -1f;
        _lastTargetB = _lastReadBackB = -1f;
    }

    // ---------------------------------------------------------------- Lautstärke-Ereignisse

    // Läuft auf einem COM-Thread von Windows -> nur minimal arbeiten, nichts blockieren.
    private void HandleVolumeNotification(AudioVolumeNotificationData data)
    {
        if (data.EventContext == OwnContext) return;   // eigenes Echo ignorieren

        // Throttling: höchstens ein Abgleich pro ThrottleMs, egal wie viele Ereignisse kommen.
        if (Interlocked.Exchange(ref _syncPending, 1) == 0)
        {
            try { _syncTimer.Change(ThrottleMs, Timeout.Infinite); }
            catch (ObjectDisposedException) { }
        }
    }

    private void OnSyncTimer()
    {
        Interlocked.Exchange(ref _syncPending, 0);
        lock (_gate)
        {
            if (!_disposed) Sync();
        }
    }

    /// <summary>
    /// Calculates the target volumes of both devices from the current volume of device 1 and
    /// applies them. Only call under lock.
    /// </summary>
    private void Sync()
    {
        if (_volA is null || _volB is null) return;

        try
        {
            // The volume of device 1 is the mix position (that's what the knob changes).
            // If it was pushed below its minimum, it is set back to the minimum.
            // Device 2 is always set from the calculated mix, so it also jumps back when changed from outside.
            CalculateMix(_volA.MasterVolumeLevelScalar, _minA, _minB, out float targetA, out float targetB);

            SetVolume(_volA, targetA, ref _lastTargetA, ref _lastReadBackA);
            SetVolume(_volB, targetB, ref _lastTargetB, ref _lastReadBackB);

            // Stummschaltung: nur reagieren, wenn sich der Zustand von Gerät 1 geändert hat.
            // (Wird Gerät 2 von außen stummgeschaltet, greifen wir bewusst nicht ein.)
            if (_syncMute)
            {
                bool muteA = _volA.Mute;
                if (muteA != _lastMuteA)
                {
                    _lastMuteA = muteA;
                    _volB.Mute = muteA;
                }
            }
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            // Gerät ist gerade verschwunden – der Geräte-Callback löst gleich einen Reconnect aus.
        }
    }

    /// <summary>
    /// The mix: device 1 is limited to minA..100 %. Where it sits inside that range (0..1) decides
    /// device 2, which runs the opposite way from 100 % down to minB.
    /// With minA = minB = 0 this is the plain "device 2 = 100 % - device 1".
    /// </summary>
    /// <param name="knobVolume">Current volume of device 1 (0..1).</param>
    /// <param name="minA">Minimum volume of device 1 (0..&lt;1).</param>
    /// <param name="minB">Minimum volume of device 2 (0..&lt;1).</param>
    internal static void CalculateMix(float knobVolume, float minA, float minB, out float volumeA, out float volumeB)
    {
        volumeA = Math.Clamp(knobVolume, minA, 1f);

        float range = 1f - minA;
        float position = range > 0f ? (volumeA - minA) / range : 1f;   // 0 = lowest, 1 = highest knob position

        volumeB = Math.Clamp(minB + (1f - position) * (1f - minB), minB, 1f);
    }

    /// <summary>Sets a device to the target volume, unless it is already there (or the driver just rounded it).</summary>
    private static void SetVolume(AudioEndpointVolume volume, float target, ref float lastTarget, ref float lastReadBack)
    {
        float current = volume.MasterVolumeLevelScalar;

        // Some devices have coarse volume steps and round the value we set.
        // If nothing has changed since our last attempt, don't set it again.
        bool isEcho = target == lastTarget && current == lastReadBack;
        if (isEcho || Math.Abs(current - target) <= Tolerance) return;

        volume.MasterVolumeLevelScalar = target;
        lastTarget = target;
        lastReadBack = volume.MasterVolumeLevelScalar;
    }

    private static float ToFraction(int percent) =>
        Math.Clamp(percent, 0, AppSettings.MaxMinVolumePercent) / 100f;

    // ---------------------------------------------------------------- Geräte-Ereignisse

    private void OnDeviceEvent(string deviceId)
    {
        bool relevant = string.Equals(deviceId, _idA, StringComparison.OrdinalIgnoreCase)
                     || string.Equals(deviceId, _idB, StringComparison.OrdinalIgnoreCase);
        if (!relevant) return;

        try { _reconnectTimer.Change(ReconnectDelayMs, Timeout.Infinite); }
        catch (ObjectDisposedException) { }
    }

    private void OnReconnectTimer()
    {
        lock (_gate)
        {
            if (!_disposed && _active) Reconnect();
        }
    }

    // ---------------------------------------------------------------- Hilfsfunktionen

    private void SetStatus(string status)
    {
        if (Status == status) return;
        Status = status;
        StatusChanged?.Invoke();
    }

    private static bool IsDeviceError(Exception ex) => ex is COMException or ArgumentException;

    private static void SafeDispose(IDisposable? disposable)
    {
        try { disposable?.Dispose(); }
        catch (Exception) { /* Aufräumen darf nie fehlschlagen (z. B. wenn das Gerät schon abgesteckt ist) */ }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Disconnect();
        }

        /*
        try { _enumerator.UnregisterEndpointNotificationCallback(_watcher); }
        catch (Exception) { }
        */

        (_watcher as IDisposable)?.Dispose();   // meldet den Callback bei Windows ab

        _syncTimer.Dispose();
        _reconnectTimer.Dispose();
        _enumerator.Dispose();
    }
}