namespace AgyQuotaMonitor.Core.Services;

public interface INetworkConnectivityChecker : IDisposable
{
    bool IsNetworkAvailable();
    event EventHandler<bool>? ConnectivityChanged;
}
