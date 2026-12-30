using System.Net;
using System.Net.NetworkInformation;

namespace AgyQuotaMonitor.Core.Services;

internal readonly record struct NetworkInterfaceSnapshot(
    OperationalStatus OperationalStatus,
    NetworkInterfaceType InterfaceType,
    IReadOnlyList<IPAddress> GatewayAddresses);

public sealed class SystemNetworkConnectivityChecker : INetworkConnectivityChecker
{
    private static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(1500);

    private readonly object _lock = new();
    private readonly TimeSpan _debounceDelay;
    private readonly NetworkAvailabilityChangedEventHandler _availabilityHandler;
    private readonly NetworkAddressChangedEventHandler _addressHandler;
    private Timer? _debounceTimer;
    private bool _lastKnownOnline;
    private bool _disposed;

    public SystemNetworkConnectivityChecker()
        : this(DefaultDebounceDelay)
    {
    }

    internal SystemNetworkConnectivityChecker(TimeSpan debounceDelay)
    {
        _debounceDelay = debounceDelay;
        _lastKnownOnline = IsNetworkAvailable();

        _availabilityHandler = (_, _) => ScheduleEvaluation();
        _addressHandler = (_, _) => ScheduleEvaluation();

        NetworkChange.NetworkAvailabilityChanged += _availabilityHandler;
        NetworkChange.NetworkAddressChanged += _addressHandler;
    }

    public event EventHandler<bool>? ConnectivityChanged;

    public bool IsNetworkAvailable()
    {
        try
        {
            var snapshots = NetworkInterface
                .GetAllNetworkInterfaces()
                .Select(nic =>
                {
                    IReadOnlyList<IPAddress> gateways;
                    try
                    {
                        gateways = nic.GetIPProperties().GatewayAddresses
                            .Select(g => g.Address)
                            .ToList();
                    }
                    catch
                    {
                        gateways = [];
                    }

                    return new NetworkInterfaceSnapshot(
                        nic.OperationalStatus,
                        nic.NetworkInterfaceType,
                        gateways);
                });

            return HasRoutableNetworkInterface(snapshots);
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
    }

    internal static bool HasRoutableNetworkInterface(IEnumerable<NetworkInterfaceSnapshot> interfaces)
    {
        foreach (var nic in interfaces)
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.InterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            if (nic.GatewayAddresses.Any(addr =>
                    !addr.Equals(IPAddress.Any) &&
                    !addr.Equals(IPAddress.None) &&
                    !addr.Equals(IPAddress.IPv6Any)))
            {
                return true;
            }
        }

        return false;
    }

    private void ScheduleEvaluation()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _debounceTimer ??= new Timer(_ => EvaluateConnectivity(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void EvaluateConnectivity()
    {
        bool currentOnline;
        EventHandler<bool>? handler;

        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }
        }

        currentOnline = IsNetworkAvailable();

        lock (_lock)
        {
            if (_disposed || currentOnline == _lastKnownOnline)
            {
                return;
            }

            _lastKnownOnline = currentOnline;
            handler = ConnectivityChanged;
        }

        handler?.Invoke(this, currentOnline);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }

        NetworkChange.NetworkAvailabilityChanged -= _availabilityHandler;
        NetworkChange.NetworkAddressChanged -= _addressHandler;
    }
}
