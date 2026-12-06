using Coffer.Core.Abstractions;

namespace Coffer.Core.Time;

/// <summary>
/// 多服务器并发取时，全部失败才退回本机时钟；结果按 <see cref="CacheLifetime"/> 缓存，
/// 避免批量任务时为每个文件重复查询。
/// </summary>
public sealed class NetworkClock
{
    private static readonly string[] DefaultServers =
    {
        "ntp.ntsc.ac.cn",
        "cn.pool.ntp.org",
        "time.windows.com",
        "pool.ntp.org",
    };

    private readonly ILog _log;
    private readonly string[] _servers;
    private readonly TimeSpan _queryTimeout;
    private readonly TimeSpan _cacheLifetime;
    private readonly object _gate = new();

    private TrustedTime? _cached;
    private DateTime _cachedAtUtc;

    public NetworkClock(
        ILog? log = null,
        IEnumerable<string>? servers = null,
        TimeSpan? queryTimeout = null,
        TimeSpan? cacheLifetime = null)
    {
        _log = log ?? NullLog.Instance;
        _servers = servers?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? DefaultServers;
        _queryTimeout = queryTimeout ?? TimeSpan.FromSeconds(2.5);
        _cacheLifetime = cacheLifetime ?? TimeSpan.FromMinutes(1);
    }

    public TimeSpan CacheLifetime => _cacheLifetime;

    /// <summary>取当前可信时间；NTP 全部不可用时返回本机时间并标记为未同步。</summary>
    public async Task<TrustedTime> GetTrustedTimeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_cached is { IsSynchronized: true } cached && DateTime.UtcNow - _cachedAtUtc < _cacheLifetime)
            {
                return cached;
            }
        }

        var pending = _servers.Select(server => QueryAsync(server, cancellationToken)).ToList();
        try
        {
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);

                var result = await finished.ConfigureAwait(false);
                if (result is null)
                {
                    continue;
                }

                lock (_gate)
                {
                    _cached = result;
                    _cachedAtUtc = DateTime.UtcNow;
                }

                _log.Info($"时间基准：{result.Source}（网络时间 {result.LocalNow:yyyy-MM-dd HH:mm:ss}）");
                return result;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        finally
        {
            // 其它未完成的查询不阻塞返回
        }

        _log.Warn("所有 NTP 服务器均不可达，本次改用本机时间；若本机时间被修改，过期校验会失准。");
        return TrustedTime.FromLocal("本机时间（未能同步网络时间）");
    }

    private async Task<TrustedTime?> QueryAsync(string server, CancellationToken cancellationToken)
    {
        try
        {
            DateTime utcNow = await SntpClient.QueryUtcAsync(server, _queryTimeout, cancellationToken).ConfigureAwait(false);
            return new TrustedTime(utcNow.ToLocalTime(), true, server);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn($"NTP 查询失败：{server}（{ex.Message}）", ex);
            return null;
        }
    }
}
