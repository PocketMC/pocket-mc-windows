using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace PocketMC.Desktop.Features.Tunnel;

/// <summary>Looks for a newer VoxelPort agent when PocketMC starts and once a day, in the background.</summary>
public sealed class VoxelPortUpdateSchedule : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24);

    private readonly Func<bool> _enabled;
    private readonly Func<bool> _installed;
    private readonly Func<CancellationToken, Task<bool>> _check;
    private readonly ILogger<VoxelPortUpdateSchedule>? _logger;
    private readonly CancellationTokenSource _stop = new();
    private Timer? _timer;

    public VoxelPortUpdateSchedule(Func<bool> enabled, Func<bool> installed, Func<CancellationToken, Task<bool>> check, ILogger<VoxelPortUpdateSchedule>? logger = null)
    {
        _enabled = enabled;
        _installed = installed;
        _check = check;
        _logger = logger;
    }

    public void Start() => _timer ??= new Timer(_ => _ = CheckNowAsync(), null, TimeSpan.FromSeconds(20), Every);

    /// <summary>Does nothing when switched off or nothing is installed yet. A failure waits for the next time.</summary>
    public async Task CheckNowAsync()
    {
        try
        {
            if (_enabled() && _installed() && await _check(_stop.Token))
            {
                _logger?.LogInformation("A newer VoxelPort agent was installed. It is used from the next tunnel start.");
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not check for a VoxelPort update. The installed version is used.");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer?.Dispose();
    }
}
