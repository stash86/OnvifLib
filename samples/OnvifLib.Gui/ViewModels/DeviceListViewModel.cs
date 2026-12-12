using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OnvifLib.Gui.Infrastructure;
using OnvifLib.Gui.Models;

namespace OnvifLib.Gui.ViewModels;

/// <summary>
/// The left-hand device list: discovery, manual add, connect, and JPEG thumbnails for connected cameras.
/// </summary>
public sealed partial class DeviceListViewModel : ObservableObject
{
  private readonly OperationRunner _runner;
  private readonly IOnvifLogger _logger;
  private readonly Func<DeviceEntry, Task<CameraSession?>> _connect;
  private CancellationTokenSource? _probeCancellation;
  private CancellationTokenSource? _thumbsCancellation;
  private Task? _thumbsTask;
  private CancellationTokenSource? _watchCancellation;
  private Task? _watchTask;
  private DateTime _nextWatchUtc = DateTime.MinValue;
  private int _reconnectBackoffSec = 5;
  private bool _suppressConnect;

  public DeviceListViewModel(
    OperationRunner runner,
    UiLogger logger,
    Func<DeviceEntry, Task<CameraSession?>> connect)
  {
    _runner = runner;
    _logger = DiagnosticUrls.ForText(logger);
    _connect = connect;
  }

  public ObservableCollection<DeviceEntry> Devices { get; } = [];

  [ObservableProperty]
  [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
  [NotifyCanExecuteChangedFor(nameof(DisconnectSelectedCommand))]
  [NotifyCanExecuteChangedFor(nameof(RemoveCommand))]
  [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
  [NotifyPropertyChangedFor(nameof(HasSelection))]
  [NotifyPropertyChangedFor(nameof(EditorTitle))]
  private DeviceEntry? _selected;

  [ObservableProperty] private string _displayName = "";
  [ObservableProperty] private string _ip = "192.168.1.10";
  [ObservableProperty] private int _port = 80;
  [ObservableProperty] private string _user = "admin";
  [ObservableProperty] private string _password = "";
  [ObservableProperty] private bool _rememberPassword;
  [ObservableProperty] private string? _xaddr;
  [ObservableProperty] private bool _allowPlaintextBasic;
  [ObservableProperty] private string _mediaOriginsText = "";
  [ObservableProperty] private string _soapOriginsText = "";
  [ObservableProperty] private string _mediaOriginsStatus = "";
  internal Func<string?>? SaveDeviceSettings { get; set; }
  [ObservableProperty] private bool _revealPassword;
  [ObservableProperty] private bool _isDiscovering;
  [ObservableProperty] private string _listStatus = "no devices yet — Discover or Add";

  public bool HasSelection => Selected is not null;

  public bool CanRememberPassword => CredentialProtector.IsAvailable;

  public string RememberPasswordHint => CredentialProtector.IsAvailable
    ? OperatingSystem.IsWindows()
      ? "Keeps this device's password encrypted with Windows DPAPI (your account only). Off by default."
      : "Keeps this device's password encrypted with a key held in your desktop keyring. Off by default."
    : CredentialProtector.UnavailableReason;

  public string EditorTitle => Selected is { } device
    ? $"Selected — {device.DisplayName}"
    : "No camera selected — Add or Discover first";

  /// <summary>Raised when the selected row or its connection changes, including a re-click of the same row.</summary>
  public event Action<DeviceEntry?>? SelectionCommitted;

  partial void OnSelectedChanged(DeviceEntry? value)
  {
    AllowPlaintextBasic = value?.AllowPlaintextBasic ?? false;
    MediaOriginsText = value is null ? "" : string.Join(Environment.NewLine, value.ApprovedMediaOrigins);
    SoapOriginsText = value is null ? "" : string.Join(Environment.NewLine, value.ApprovedSoapOrigins);
    MediaOriginsStatus = "";
    if (value is not null)
    {
      DisplayName = value.DisplayName;
      Ip = value.Ip;
      Port = value.Port;
      User = value.User;
      Password = value.Password;
      RememberPassword = value.RememberPassword;
      Xaddr = value.Xaddr;
    }

    SelectionCommitted?.Invoke(value);
    if (!_suppressConnect && value is { IsConnected: false, State: not DeviceConnectionState.Connecting })
      _ = ConnectCoreAsync(value);
  }

  public void Load(IEnumerable<SavedDevice> saved, string defaultIp, int defaultPort, string defaultUser, string defaultPassword, bool remember)
  {
    _suppressConnect = true;
    try
    {
      Devices.Clear();
      foreach (var item in saved)
      {
        if (string.IsNullOrWhiteSpace(item.Ip)) continue;
        Devices.Add(DeviceEntry.FromSaved(item));
      }

      if (Devices.Count > 0)
      {
        Selected = Devices[0];
        ListStatus = $"{Devices.Count} remembered device(s)";
      }
      else
      {
        Ip = defaultIp;
        Port = defaultPort;
        User = defaultUser;
        Password = remember ? defaultPassword : "";
        RememberPassword = remember;
      }
    }
    finally { _suppressConnect = false; }
  }

  /// <summary>Connect the selected camera if it is not already. Used once the shell has finished restoring.</summary>
  public void ConnectSelectedIfNeeded()
  {
    if (Selected is { IsConnected: false, State: not DeviceConnectionState.Connecting } device)
      _ = ConnectCoreAsync(device);
  }

  public IReadOnlyList<SavedDevice> Snapshot() => Devices.Select(d => d.ToSaved()).ToList();

  internal void CopyConnectionSettingsTo(AppSettings settings)
  {
    settings.Ip = Ip;
    settings.Port = Port;
    settings.User = User;
    settings.RememberPassword = RememberPassword;
    settings.Password = Password;
    settings.Devices = Snapshot().ToList();
  }

  internal DeviceEntry AddDiscoveredDevice(DiscoveredDevice device, bool select = true) =>
    AddOrUpdate(device.Ip, device.Port, device.XAddrs.FirstOrDefault(), device.Name ?? device.Hardware, select: select);

  /// <summary>Without explicit credentials, new entries start anonymous and existing entries keep their login.</summary>
  public DeviceEntry AddOrUpdate(string ip, int port, string? xaddr, string? name = null, string? user = null, string? password = null, bool select = true)
  {
    var existing = Devices.FirstOrDefault(d => d.Ip == ip && d.Port == port);
    if (existing is not null)
    {
      // A saved service may use a gateway. Discovery may refresh its path only within that origin.
      if (xaddr is { Length: > 0 } && (user is not null || password is not null || HasServiceOrigin(existing, xaddr)))
        SetDeviceAddress(existing, ip, port, xaddr);
      if (name is { Length: > 0 }) existing.DisplayName = name;
      if (user is { Length: > 0 }) existing.User = user;
      if (password is { Length: > 0 } && string.IsNullOrEmpty(existing.Password)) existing.Password = password;
      if (select) Selected = existing;
      return existing;
    }

    var entry = new DeviceEntry
    {
      Ip = ip,
      Port = port,
      Xaddr = xaddr,
      User = user ?? "",
      Password = password ?? "",
      RememberPassword = password is not null && RememberPassword,
      DisplayName = name is { Length: > 0 } ? name : $"{ip}:{port}",
    };
    Devices.Add(entry);
    if (select) Selected = entry;
    ListStatus = $"{Devices.Count} device(s)";
    return entry;
  }

  private static bool HasServiceOrigin(DeviceEntry device, string url)
  {
    if (!Uri.TryCreate(url, UriKind.Absolute, out var candidate)) return false;
    try
    {
      // A fresh policy accepts only the configured HTTP(S) origin, including any IPv6 interface scope.
      return new MediaCredentialPolicy(Camera.CreateUrl(device.Ip, device.Port, device.Xaddr)).AllowsSnapshot(candidate);
    }
    catch (ArgumentException) { return false; }
  }

  internal void UseScannedCamera(ScannedCamera scan)
  {
    var device = AddOrUpdate(scan.Ip, scan.Port, null, select: false);
    // A scan authorizes this pair for the scanned origin. Keep any existing password and
    // keep a different remembered account even when its stored password is empty.
    if (device.Password.Length == 0 && (!device.RememberPassword || device.User == scan.User)
        && HasServiceOrigin(device, scan.Url))
    {
      device.User = scan.User;
      device.Password = scan.Password;
      if (ReferenceEquals(device, Selected))
      {
        User = device.User;
        Password = device.Password;
      }
    }
    if (ReferenceEquals(device, Selected)) ConnectSelectedIfNeeded();
    else Selected = device;
  }

  [RelayCommand]
  private void Add()
  {
    if (string.IsNullOrWhiteSpace(Ip))
    {
      _runner.Report("Enter an address first", isError: true);
      return;
    }

    var entry = AddOrUpdate(Ip.Trim(), Port, BlankToNull(Xaddr), user: User, password: Password);
    ListStatus = $"added {entry.AddressText}";
  }

  [RelayCommand(CanExecute = nameof(CanApply))]
  private void Apply()
  {
    if (Selected is not { } device) return;
    ApplyFieldsToSelected();
    OnPropertyChanged(nameof(EditorTitle));
    ListStatus = device.IsConnected
      ? $"updated {device.DisplayName} ({device.AddressText}) — Connect again if the address or password changed"
      : $"updated {device.DisplayName} ({device.AddressText})";
    _runner.Report(ListStatus);
  }

  private bool CanApply() => Selected is not null;

  [RelayCommand]
  private void ApplyMediaOrigins()
  {
    if (Selected is not { } device) return;
    if (!device.CanEditMediaAccess)
    {
      MediaOriginsStatus = "Disconnect this camera before changing server access.";
      return;
    }

    var options = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
    var origins = MediaOriginsText.Split(['\r', '\n'], options);
    var soapOrigins = SoapOriginsText.Split(['\r', '\n'], options);
    try
    {
      var url = Camera.CreateUrl(device.Ip, device.Port, device.Xaddr);
      CameraSession.CreateMediaCredentials(url, origins);
      CameraSession.CreateSoapCredentials(url, soapOrigins);
    }
    catch (FormatException ex) { MediaOriginsStatus = ex.Message; return; }
    catch (ArgumentException) { MediaOriginsStatus = "Apply a valid camera address before changing server access."; return; }

    device.ApprovedMediaOrigins = origins;
    device.ApprovedSoapOrigins = soapOrigins;
    MediaOriginsText = string.Join(Environment.NewLine, origins);
    SoapOriginsText = string.Join(Environment.NewLine, soapOrigins);
    MediaOriginsStatus = SaveDeviceSettings?.Invoke() is null
      ? "Server access updated for this camera."
      : "Server access changed for this session. Saving settings failed. See the Log tab.";
  }

  [RelayCommand(CanExecute = nameof(CanConnect))]
  private async Task ConnectAsync()
  {
    ApplyFieldsToSelected();
    if (Selected is null)
    {
      // This command awaits the connection itself. Add normally connects when it selects a row.
      _suppressConnect = true;
      try { Add(); }
      finally { _suppressConnect = false; }
    }
    if (Selected is not { } device) return;

    if (device.IsConnected)
    {
      if (MatchesLiveSession(device))
      {
        SelectionCommitted?.Invoke(device);
        return;
      }

      await DisconnectAsync(device).ConfigureAwait(true);
    }

    await ConnectCoreAsync(device).ConfigureAwait(true);
  }

  private bool CanConnect() => Selected is not { State: DeviceConnectionState.Connecting };

  [RelayCommand(CanExecute = nameof(CanDisconnect))]
  private async Task DisconnectSelectedAsync()
  {
    if (Selected is not { } device) return;
    device.WantConnected = false;
    device.EverConnected = false;
    await DisconnectAsync(device).ConfigureAwait(true);
  }

  private bool CanDisconnect() => Selected?.WantConnected == true;

  private async Task ConnectCoreAsync(DeviceEntry device)
  {
    var generation = ++device.ConnectionGeneration;
    device.WantConnected = true;
    device.State = DeviceConnectionState.Connecting;
    device.ErrorText = "";
    ConnectCommand.NotifyCanExecuteChanged();
    DisconnectSelectedCommand.NotifyCanExecuteChanged();

    CameraSession? session;
    try
    {
      session = await _connect(device).ConfigureAwait(true);
    }
    catch (Exception ex)
    {
      if (generation != device.ConnectionGeneration) return;
      if (!device.EverConnected) device.WantConnected = false;
      device.State = DeviceConnectionState.Error;
      device.ErrorText = ex.Message;
      _runner.Report($"Connect {device.AddressText} — {ex.Message}", isError: true);
      ConnectCommand.NotifyCanExecuteChanged();
      DisconnectSelectedCommand.NotifyCanExecuteChanged();
      return;
    }

    // A disconnect may have revoked approvals and started a new session while this one was opening.
    if (generation != device.ConnectionGeneration || !device.WantConnected)
    {
      session?.Dispose();
      return;
    }

    if (session is null)
    {
      if (!device.EverConnected) device.WantConnected = false;
      device.State = DeviceConnectionState.Error;
      if (string.IsNullOrEmpty(device.ErrorText)) device.ErrorText = "connection failed";
      ConnectCommand.NotifyCanExecuteChanged();
      DisconnectSelectedCommand.NotifyCanExecuteChanged();
      return;
    }

    device.EverConnected = true;
    device.Session = session;
    if (session.DeviceInfo is { } info)
    {
      var label = $"{info.Manufacturer} {info.Model}".Trim();
      if (label.Length > 0) device.DisplayName = label;
    }

    ConnectCommand.NotifyCanExecuteChanged();
    DisconnectSelectedCommand.NotifyCanExecuteChanged();
    EnsureThumbs();
    EnsureWatch();
    _reconnectBackoffSec = 5;

    // Do not steal the selection if the user clicked another row while this one was connecting.
    if (ReferenceEquals(Selected, device))
    {
      DisplayName = device.DisplayName;
      OnPropertyChanged(nameof(EditorTitle));
      SelectionCommitted?.Invoke(device);
    }
  }

  public async Task DisconnectAsync(DeviceEntry device)
  {
    device.ConnectionGeneration++;
    var session = device.Session;
    device.Session = null;
    if (!device.WantConnected) device.State = DeviceConnectionState.Disconnected;
    else if (device.State != DeviceConnectionState.Connecting)
      device.State = DeviceConnectionState.Error;
    device.SetThumbnail(null);
    if (session is not null)
    {
      try { session.Dispose(); }
      catch (Exception ex) { _logger.Warning($"disposing {device.AddressText}: {ex.Message}"); }
    }

    DisconnectSelectedCommand.NotifyCanExecuteChanged();
    ConnectCommand.NotifyCanExecuteChanged();
    if (ReferenceEquals(device, Selected)) SelectionCommitted?.Invoke(device);
  }

  [RelayCommand(CanExecute = nameof(CanRemove))]
  private async Task RemoveAsync()
  {
    if (Selected is not { } device) return;
    device.WantConnected = false;
    device.EverConnected = false;
    await DisconnectAsync(device).ConfigureAwait(true);
    device.DisposeThumbnail();
    var index = Devices.IndexOf(device);
    if (Devices.Count == 1)
    {
      // Removing the row can synchronously clear the bound selection. Its editor values are
      // also the next connection defaults, so clear them before that notification.
      RevealPassword = false;
      Password = "";
      RememberPassword = false;
      User = "";
      Ip = "";
      Port = 80;
      Xaddr = null;
      DisplayName = "";
    }
    Devices.Remove(device);
    Selected = Devices.Count == 0 ? null : Devices[Math.Clamp(index, 0, Devices.Count - 1)];
    ListStatus = Devices.Count == 0 ? "no devices" : $"{Devices.Count} device(s)";
    if (SaveDeviceSettings?.Invoke() is not null)
      ListStatus = "Removed for this session. Could not save settings. The camera may return on restart. See the Log tab.";
  }

  private bool CanRemove() => Selected is not null;

  [RelayCommand]
  private async Task DiscoverAsync()
  {
    _probeCancellation?.Cancel();
    _probeCancellation = new CancellationTokenSource();
    var token = _probeCancellation.Token;
    IsDiscovering = true;

    var (ok, result) = await _runner.RunAsync("WS-Discovery",
      () => WsDiscovery.ProbeAsync(TimeSpan.FromSeconds(4), token, _logger));

    IsDiscovering = false;
    if (!ok || result is null) { ListStatus = "discovery failed — see the Log tab"; return; }

    if (!result.ScanOk)
    {
      ListStatus = "Could not probe — no interface joined 239.255.255.250:3702";
      return;
    }

    ImportDiscoveryResults(result.Devices);
  }

  internal void ImportDiscoveryResults(IReadOnlyList<DiscoveredDevice> devices)
  {
    DeviceEntry? firstFound = null;
    foreach (var device in devices)
    {
      var entry = AddDiscoveredDevice(device, select: false);
      firstFound ??= entry;
    }

    if (Selected is null && firstFound is not null) Selected = firstFound;

    ListStatus = devices.Count == 0
      ? "discovery finished — nothing answered"
      : $"discovery found {devices.Count} device(s)";
  }

  [RelayCommand]
  private void CancelDiscover() => _probeCancellation?.Cancel();

  public void ApplyFieldsToSelected()
  {
    if (Selected is not { } device) return;
    SetDeviceAddress(device, Ip.Trim(), Port, BlankToNull(Xaddr));
    if (device.CanEditMediaAccess) device.AllowPlaintextBasic = AllowPlaintextBasic;
    device.User = User;
    device.Password = Password;
    device.RememberPassword = RememberPassword;

    var name = DisplayName.Trim();
    device.DisplayName = name.Length == 0 || LooksLikeAddress(name)
      ? $"{device.Ip}:{device.Port}"
      : name;
    DisplayName = device.DisplayName;
  }

  private void SetDeviceAddress(DeviceEntry device, string ip, int port, string? xaddr)
  {
    if (device.Ip != ip || device.Port != port
        || (device.Xaddr != xaddr && !HasServiceOrigin(device, Camera.CreateUrl(ip, port, xaddr))))
    {
      device.ApprovedMediaOrigins = [];
      device.ApprovedSoapOrigins = [];
      device.AllowPlaintextBasic = false;
      if (ReferenceEquals(device, Selected))
      {
        AllowPlaintextBasic = false;
        MediaOriginsText = "";
        SoapOriginsText = "";
        MediaOriginsStatus = "";
      }
    }
    device.Ip = ip;
    device.Port = port;
    device.Xaddr = xaddr;
  }

  private static bool MatchesLiveSession(DeviceEntry device) =>
    device.Session is { Camera: var camera }
    && camera.Ip == device.Ip
    && camera.Port == device.Port
    && camera.Url == Camera.CreateUrl(device.Ip, device.Port, device.Xaddr)
    && camera.User == device.User
    && camera.Password == device.Password;

  private static string? BlankToNull(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Trim();

  public void EnsureThumbs()
  {
    if (_thumbsTask is { IsCompleted: false }) return;
    _thumbsCancellation?.Cancel();
    _thumbsCancellation = new CancellationTokenSource();
    _thumbsTask = Task.Run(() => ThumbLoopAsync(_thumbsCancellation.Token));
  }

  public void EnsureWatch()
  {
    if (_watchTask is { IsCompleted: false }) return;
    _watchCancellation?.Cancel();
    _watchCancellation = new CancellationTokenSource();
    _watchTask = Task.Run(() => WatchLoopAsync(_watchCancellation.Token));
  }

  public async Task ShutdownAsync()
  {
    _probeCancellation?.Cancel();
    _thumbsCancellation?.Cancel();
    _watchCancellation?.Cancel();
    if (_watchTask is { } watch)
    {
      try { await watch.ConfigureAwait(false); }
      catch (OperationCanceledException) { }
    }
    if (_thumbsTask is { } thumbs)
    {
      try { await thumbs.ConfigureAwait(false); }
      catch (OperationCanceledException) { }
    }

    foreach (var device in Devices.ToList())
    {
      device.WantConnected = false;
      device.EverConnected = false;
      await DisconnectAsync(device).ConfigureAwait(true);
      device.DisposeThumbnail();
    }
  }

  private async Task WatchLoopAsync(CancellationToken cancellation)
  {
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
    try
    {
      while (await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false))
      {
        if (DateTime.UtcNow < _nextWatchUtc) continue;

        DeviceEntry? device = null;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
          device = Selected is { WantConnected: true, State: not DeviceConnectionState.Connecting }
            ? Selected
            : null;
        });

        if (device is null) continue;

        var alive = false;
        if (device.Session is { } session)
        {
          try { alive = await session.Camera.IsAlive().ConfigureAwait(false); }
          catch (Exception ex)
          {
            _logger.Warning($"watch {device.AddressText}: {ex.Message}");
          }
        }
        else if (!device.EverConnected)
        {
          continue;
        }

        if (alive)
        {
          _reconnectBackoffSec = 5;
          _nextWatchUtc = DateTime.UtcNow.AddSeconds(12);
          continue;
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
          _runner.Report($"Camera {device.AddressText} dropped — reconnecting…", isError: true));

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
          if (!ReferenceEquals(Selected, device) || !device.WantConnected) return;
          device.ErrorText = "reconnecting…";
          await ReconnectAsync(device);
        });
        _nextWatchUtc = DateTime.UtcNow.AddSeconds(_reconnectBackoffSec);
        _reconnectBackoffSec = Math.Min(30, _reconnectBackoffSec * 2);
      }
    }
    catch (OperationCanceledException) { }
  }

  private async Task ReconnectAsync(DeviceEntry device)
  {
    if (!device.WantConnected || device.State == DeviceConnectionState.Connecting) return;
    await DisconnectAsync(device).ConfigureAwait(true);
    await ConnectCoreAsync(device).ConfigureAwait(true);
  }

  private async Task ThumbLoopAsync(CancellationToken cancellation)
  {
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
    try
    {
      while (await timer.WaitForNextTickAsync(cancellation).ConfigureAwait(false))
      {
        var connected = await Dispatcher.UIThread.InvokeAsync(() =>
          Devices.Where(d => d.Session?.Media is not null)
            .Select(d => (Device: d, Session: d.Session!, Address: d.AddressText)).ToArray());

        foreach (var (device, session, address) in connected)
        {
          if (cancellation.IsCancellationRequested) return;

          ImageResult? image = null;
          try { image = await session.Media!.GetImage().ConfigureAwait(false); }
          catch (Exception ex) { _logger.Warning($"thumbnail {address}: {ex.Message}"); }

          if (cancellation.IsCancellationRequested) return;
          if (image?.Data is not { Length: > 0 }) continue;
          if (image.MimeType is { Length: > 0 } mime && !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            continue;

          Bitmap? bitmap;
          try
          {
            bitmap = SnapshotBitmap.Decode(image.Data, thumbnail: true);
          }
          catch (Exception ex)
          {
            _logger.Warning($"thumbnail decode {address}: {ex.Message}");
            continue;
          }

          try
          {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
              if (cancellation.IsCancellationRequested || !ReferenceEquals(device.Session, session)) return;
              device.SetThumbnail(bitmap);
              bitmap = null;
            });
          }
          finally { bitmap?.Dispose(); }
        }
      }
    }
    catch (OperationCanceledException) { }
  }

  private static bool LooksLikeAddress(string name) => name.Contains(':') && name.Any(char.IsDigit);
}
