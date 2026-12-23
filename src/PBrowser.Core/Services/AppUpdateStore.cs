using PBrowser.Core.Models;

namespace PBrowser.Core.Services;

/// <summary>
/// Stores the result of the last PBrowser (app) update check against GitHub
/// releases so automatic checks run at most once per day across restarts.
/// </summary>
public sealed class AppUpdateStore
{
    private readonly string _filePath;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AppUpdateStore(string filePath)
    {
        _filePath = filePath;
        Current = Normalize(JsonFile.Read<AppUpdateState>(filePath));
    }

    public AppUpdateState Current { get; private set; }

    public async Task SaveAsync(AppUpdateState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var copy = Normalize(state);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Current = copy;
            await JsonFile.WriteAsync(_filePath, copy).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public static AppUpdateState Clone(AppUpdateState state) => new()
    {
        LastCheckedAt = state.LastCheckedAt,
        LastResult = state.LastResult,
        LastCheckedVersion = state.LastCheckedVersion
    };

    private static AppUpdateState Normalize(AppUpdateState? state)
    {
        var result = state is null ? new AppUpdateState() : Clone(state);
        result.LastResult = (result.LastResult ?? "").Trim();
        if (result.LastResult.Length > 400)
            result.LastResult = result.LastResult[..400];
        result.LastCheckedVersion = (result.LastCheckedVersion ?? "").Trim();
        if (result.LastCheckedVersion.Length > 64)
            result.LastCheckedVersion = result.LastCheckedVersion[..64];
        return result;
    }
}