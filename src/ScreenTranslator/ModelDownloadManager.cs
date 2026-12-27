using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ScreenTranslator.Core.Translation;

namespace ScreenTranslator
{
    /// <summary>Downloads models one after another in the background; events are raised on the UI thread.</summary>
    internal sealed class ModelDownloadManager : IDisposable
    {
        private readonly ModelDownloader _downloader = new ModelDownloader();
        private readonly OfflineTranslator _offline;
        private readonly SynchronizationContext _ui;
        private CancellationTokenSource _cts;

        public ModelDownloadManager(OfflineTranslator offline)
        {
            _offline = offline;
            _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        }

        public bool IsBusy => _cts != null;
        public ModelInfo Current { get; private set; }

        /// <summary>(model, received bytes, total bytes)</summary>
        public event Action<ModelInfo, long, long> Progress;
        /// <summary>(model, error message or null)</summary>
        public event Action<ModelInfo, string> Finished;
        public event Action StateChanged;

        public async Task DownloadAsync(IEnumerable<ModelInfo> models, DownloadSource source)
        {
            if (IsBusy) return;
            _cts = new CancellationTokenSource();
            StateChanged?.Invoke();
            try
            {
                foreach (var model in models.Where(m => !_offline.IsInstalled(m) || !OnnxOptimizer.IsOptimized(_offline.ModelDirectory(m))).ToList())
                {
                    Current = model;
                    StateChanged?.Invoke();
                    var progress = new Progress<DownloadProgress>(p => Progress?.Invoke(model, p.Received, p.Total));
                    try
                    {
                        await _downloader.DownloadAsync(model, _offline.ModelDirectory(model), source, progress, _cts.Token);
                        Finished?.Invoke(model, null);
                    }
                    catch (OperationCanceledException)
                    {
                        Finished?.Invoke(model, "已取消下载。");
                        break;
                    }
                    catch (Exception ex)
                    {
                        Log.Write("下载模型失败 " + model.Id, ex);
                        Finished?.Invoke(model, ex.Message);
                        break;
                    }
                }
            }
            finally
            {
                Current = null;
                _cts.Dispose();
                _cts = null;
                StateChanged?.Invoke();
            }
        }

        public void Cancel() => _cts?.Cancel();

        public void Dispose()
        {
            Cancel();
            _downloader.Dispose();
        }
    }
}
