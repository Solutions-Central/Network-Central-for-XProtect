using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetworkCentral.Core.Service
{
    /// <summary>
    /// Runs a <see cref="NetworkService"/> on its own: UniFi is read on one loop and XProtect plus the
    /// recovery engine on another, so a slow console never delays noticing a camera that went offline.
    /// </summary>
    public sealed class NetworkServiceHost : IDisposable
    {
        private readonly NetworkService _service;
        private readonly Action<string, Exception> _log;
        private CancellationTokenSource? _stop;
        private Task? _networkLoop;
        private Task? _cameraLoop;

        public NetworkServiceHost(NetworkService service, Action<string, Exception> log)
        {
            _service = service;
            _log = log;
        }

        public TimeSpan NetworkInterval { get; set; } = TimeSpan.FromSeconds(15);

        public TimeSpan CameraInterval { get; set; } = TimeSpan.FromSeconds(5);

        public void Start()
        {
            if (_stop != null) return;
            _stop = new CancellationTokenSource();
            CancellationToken token = _stop.Token;
            _networkLoop = Task.Run(() => LoopAsync("network", NetworkInterval, ct => _service.ReadNetworkAsync(ct), token));
            _cameraLoop = Task.Run(() => LoopAsync("cameras", CameraInterval, async ct =>
            {
                _service.ReadCameras();
                await _service.TickAsync(ct).ConfigureAwait(false);
            }, token));
        }

        public void Stop()
        {
            CancellationTokenSource? stop = _stop;
            if (stop == null) return;
            _stop = null;
            stop.Cancel();
            try
            {
                Task.WaitAll(new[] { _networkLoop!, _cameraLoop! }, TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
                // Loops end by cancellation.
            }

            stop.Dispose();
        }

        public void Dispose() => Stop();

        private async Task LoopAsync(string name, TimeSpan interval, Func<CancellationToken, Task> work, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                DateTime started = DateTime.UtcNow;
                try
                {
                    await work(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // Keep running: one bad reading must never stop recovery for good.
                    _log(name, ex);
                }

                TimeSpan wait = interval - (DateTime.UtcNow - started);
                if (wait < TimeSpan.FromMilliseconds(250)) wait = TimeSpan.FromMilliseconds(250);
                try
                {
                    await Task.Delay(wait, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
