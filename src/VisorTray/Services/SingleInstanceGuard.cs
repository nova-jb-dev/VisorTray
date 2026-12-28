namespace VisorTray.Services;

internal sealed class SingleInstanceGuard : IDisposable
{
    private Mutex? _mutex;
    private bool _ownsMutex;

    public bool IsPrimaryInstance => _ownsMutex;

    public SingleInstanceGuard(string mutexName)
    {
        _mutex = new Mutex(initiallyOwned: true, name: mutexName, createdNew: out _ownsMutex);
    }

    public void Dispose()
    {
        if (_mutex is null)
        {
            return;
        }

        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Already released or owned by another thread
            }
            _ownsMutex = false;
        }

        _mutex.Dispose();
        _mutex = null;
    }
}
