using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

namespace Scorpio.Auditing
{
    internal sealed class AuditScope : IAuditScope
    {
        private const string _truncatedMarker = "...[TRUNCATED]";

        private readonly object _sync = new object();
        private readonly AuditingManager _manager;
        private readonly IAuditContributor[] _contributors;
        private readonly IAuditingStore _store;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger _logger;
        private readonly Stopwatch _stopwatch;
        private readonly bool _includeStackTrace;
        private readonly int _maxActionsPerScope;
        private readonly int _maxExceptionMessageLength;
        private readonly int _maxStackTraceLength;

        private IDisposable _ambientHandle;
        private int _ambientReleased;
        private int _disposed;
        private bool _frozen;
        private Task<AuditSaveResult> _saveTask;

        internal AuditScope(
            AuditingManager manager,
            AuditingOptions options,
            AuditInfo info,
            IEnumerable<IAuditContributor> contributors,
            IAuditingStore store,
            IServiceProvider serviceProvider,
            ILogger logger)
        {
            options ??= new AuditingOptions();
            Info = info ?? throw new ArgumentNullException(nameof(info));
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _contributors = new List<IAuditContributor>(contributors ?? Array.Empty<IAuditContributor>()).ToArray();
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _includeStackTrace = options.IncludeStackTrace;
            _maxActionsPerScope = options.MaxActionsPerScope;
            _maxExceptionMessageLength = options.MaxExceptionMessageLength;
            _maxStackTraceLength = options.MaxStackTraceLength;
            _stopwatch = Stopwatch.StartNew();
        }

        public AuditInfo Info { get; }

        internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        internal bool IsFrozen
        {
            get
            {
                lock (_sync)
                {
                    return _frozen;
                }
            }
        }

        internal void AttachAmbient(IDisposable ambientHandle)
        {
            _ambientHandle = ambientHandle ?? throw new ArgumentNullException(nameof(ambientHandle));
        }

        /// <summary>
        /// Releases this scope's ambient registration at most once.
        /// </summary>
        internal bool ReleaseAmbientHandle()
        {
            if (Interlocked.Exchange(ref _ambientReleased, 1) != 0)
            {
                return false;
            }

            var handle = _ambientHandle;
            _ambientHandle = null;
            handle?.Dispose();
            return handle != null;
        }

        public void AddAction(AuditActionInfo action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            lock (_sync)
            {
                if (_frozen)
                {
                    _logger.LogWarning("Ignoring auditing action {TypeName}.{MethodName} for audit {AuditId} because the scope is already being saved.", action.TypeName, action.MethodName, Info.Id);
                    return;
                }

                if (_maxActionsPerScope <= 0 || Info.Actions.Count >= _maxActionsPerScope)
                {
                    Info.DroppedActions++;
                    _logger.LogWarning("Dropping auditing action {TypeName}.{MethodName} for audit {AuditId}: the limit of {MaxActionsPerScope} actions was reached.", action.TypeName, action.MethodName, Info.Id, _maxActionsPerScope);
                    return;
                }

                Info.Actions.Add(action);
            }
        }

        public void AddException(Exception exception)
        {
            if (exception == null)
            {
                throw new ArgumentNullException(nameof(exception));
            }

            var type = exception.GetType();
            var snapshot = new AuditExceptionInfo
            {
                TypeName = type.FullName ?? type.Name,
                Message = Truncate(exception.Message, _maxExceptionMessageLength),
                StackTrace = _includeStackTrace ? Truncate(exception.StackTrace, _maxStackTraceLength) : null,
            };

            lock (_sync)
            {
                if (_frozen)
                {
                    _logger.LogWarning("Ignoring auditing exception {ExceptionType} for audit {AuditId} because the scope is already being saved.", snapshot.TypeName, Info.Id);
                    return;
                }

                Info.Exceptions.Add(snapshot);
            }
        }

        public Task<AuditSaveResult> SaveAsync(CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                if (_saveTask != null)
                {
                    return _saveTask;
                }

                Info.ExecutionDuration = _stopwatch.Elapsed;
                _frozen = true;
                _saveTask = SaveCoreAsync(cancellationToken);
                return _saveTask;
            }
        }

        private async Task<AuditSaveResult> SaveCoreAsync(CancellationToken cancellationToken)
        {
            if (Info.Actions.Count == 0)
            {
                _logger.LogDebug("Skipping audit {AuditId} because it has no actions.", Info.Id);
                return AuditSaveResult.Skipped;
            }

            foreach (var contributor in _contributors)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogInformation("Canceling audit {AuditId} before contributors completed because the save token was canceled.", Info.Id);
                    return AuditSaveResult.Canceled;
                }

                try
                {
                    var context = new AuditContributionContext(_serviceProvider, Info);
                    var task = contributor.ContributeAsync(context, cancellationToken);
                    if (task != null)
                    {
                        await task.ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Audit contributor {Contributor} was canceled for audit {AuditId}.", contributor.GetType().FullName, Info.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Audit contributor {Contributor} failed for audit {AuditId}; continuing.", contributor.GetType().FullName, Info.Id);
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogInformation("Canceling audit {AuditId} before storage because the save token was canceled.", Info.Id);
                return AuditSaveResult.Canceled;
            }

            try
            {
                var task = _store.SaveAsync(Info, cancellationToken);
                if (task != null)
                {
                    await task.ConfigureAwait(false);
                }

                return AuditSaveResult.Saved;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning("Audit storage was canceled for audit {AuditId}.", Info.Id);
                return AuditSaveResult.Canceled;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to save audit {AuditId}.", Info.Id);
                return AuditSaveResult.Failed;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _manager.CleanupAmbient();
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            if (maxLength < 0)
            {
                maxLength = 0;
            }

            if (value.Length <= maxLength)
            {
                return value;
            }

            if (maxLength <= _truncatedMarker.Length)
            {
                return _truncatedMarker.Substring(0, maxLength);
            }

            return value.Substring(0, maxLength - _truncatedMarker.Length) + _truncatedMarker;
        }
    }
}
