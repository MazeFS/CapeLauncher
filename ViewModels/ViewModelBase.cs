using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace CapeLandLauncher.ViewModels;

public abstract class ViewModelBase : ObservableObject, IDisposable
{
    private bool _disposed;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;
        if (disposing)
        {
            OnDisposing();
        }
        _disposed = true;
    }

    protected virtual void OnDisposing() { }
}
