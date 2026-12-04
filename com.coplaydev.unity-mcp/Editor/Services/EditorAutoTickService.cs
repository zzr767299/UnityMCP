using System;
using System.Threading;
using MCPForUnity.Editor.Helpers;
using UnityEditor;
using UnityEngine;

namespace MCPForUnity.Editor.Services
{
    /// <summary>
    /// Maintains session-scoped background editor ticking (autotick) and temporary
    /// <see cref="Application.runInBackground"/> overrides for Play Mode verification,
    /// without mutating ProjectSettings or EditorPrefs on disk.
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorAutoTickService
    {
        private const string SessionKeyAutoTickEnabled = "MCPForUnity.AutoTick.Enabled";
        private const string SessionKeyAutoTickIntervalMs = "MCPForUnity.AutoTick.IntervalMs";
        private const string SessionKeyAutoTickPersist = "MCPForUnity.AutoTick.Persist";
        private const string SessionKeyAutoTickPumpCount = "MCPForUnity.AutoTick.PumpCount";

        private const string SessionKeyRunInBgOverridden = "MCPForUnity.Play.RunInBgOverridden";
        private const string SessionKeyPrevRunInBg = "MCPForUnity.Play.PrevRunInBg";

        internal const int DefaultIntervalMs = 16;
        internal const int MinIntervalMs = 10;
        internal const int MaxIntervalMs = 5000;

        private static readonly object TimerLock = new object();
        private static SynchronizationContext _mainThreadContext;
        private static Timer _timer;
        private static volatile bool _enabled;
        private static volatile bool _isReloading;
        private static int _intervalMs = DefaultIntervalMs;
        private static bool _persist = true;
        private static int _pumpPending;
        private static long _pumpCount;
        private static bool _updateHooked;

        public static bool IsEnabled => _enabled;
        public static int IntervalMs => _intervalMs;
        public static bool Persist => _persist;
        public static long PumpCount => Interlocked.Read(ref _pumpCount);

        public static bool IsRunInBackgroundOverridden =>
            SessionState.GetBool(SessionKeyRunInBgOverridden, false);

        public static bool? PreviousRunInBackground =>
            IsRunInBackgroundOverridden
                ? SessionState.GetBool(SessionKeyPrevRunInBg, false)
                : (bool?)null;

        static EditorAutoTickService()
        {
            try
            {
                _mainThreadContext = SynchronizationContext.Current;
                _isReloading = false;

                AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
                EditorApplication.quitting += OnEditorQuitting;
                EditorApplication.playModeStateChanged += OnPlayModeStateChanged;

                // Restore persistent autotick across domain reloads (e.g. Play mode entry / compile).
                if (SessionState.GetBool(SessionKeyAutoTickEnabled, false)
                    && SessionState.GetBool(SessionKeyAutoTickPersist, true))
                {
                    int savedInterval = ClampInterval(
                        SessionState.GetInt(SessionKeyAutoTickIntervalMs, DefaultIntervalMs));
                    _pumpCount = Math.Max(0, SessionState.GetInt(SessionKeyAutoTickPumpCount, 0));
                    _enabled = true;
                    _intervalMs = savedInterval;
                    _persist = true;
                    StartTicking(savedInterval);
                }

                // Re-apply temporary runInBackground after Play mode domain reload.
                if (IsRunInBackgroundOverridden && EditorApplication.isPlaying)
                {
                    Application.runInBackground = true;
                }
            }
            catch (Exception ex)
            {
                McpLog.Warn($"[EditorAutoTickService] Failed to initialize: {ex.Message}");
            }
        }

        public static void SetAutoTick(bool enable, int intervalMs = DefaultIntervalMs, bool persist = true)
        {
            int clampedInterval = ClampInterval(intervalMs);
            _persist = persist;

            if (enable)
            {
                _intervalMs = clampedInterval;
                _enabled = true;

                if (persist)
                {
                    SessionState.SetBool(SessionKeyAutoTickEnabled, true);
                    SessionState.SetInt(SessionKeyAutoTickIntervalMs, clampedInterval);
                    SessionState.SetBool(SessionKeyAutoTickPersist, true);
                }
                else
                {
                    SessionState.EraseBool(SessionKeyAutoTickEnabled);
                    SessionState.EraseInt(SessionKeyAutoTickIntervalMs);
                    SessionState.EraseBool(SessionKeyAutoTickPersist);
                }

                StartTicking(clampedInterval);
                NudgePlayerLoop();
            }
            else
            {
                _enabled = false;
                SessionState.EraseBool(SessionKeyAutoTickEnabled);
                SessionState.EraseInt(SessionKeyAutoTickIntervalMs);
                SessionState.EraseBool(SessionKeyAutoTickPersist);
                SessionState.EraseInt(SessionKeyAutoTickPumpCount);

                StopTimer();
                UnhookUpdate();
            }
        }

        public static (bool previous, bool current) EnableTemporaryRunInBackground()
        {
            if (!IsRunInBackgroundOverridden)
            {
                bool prev = EditorApplication.isPlaying
                    ? Application.runInBackground
                    : PlayerSettings.runInBackground;
                SessionState.SetBool(SessionKeyPrevRunInBg, prev);
                SessionState.SetBool(SessionKeyRunInBgOverridden, true);
            }

            if (EditorApplication.isPlaying)
            {
                Application.runInBackground = true;
            }

            return (SessionState.GetBool(SessionKeyPrevRunInBg, false), EditorApplication.isPlaying ? Application.runInBackground : true);
        }

        public static void ClearTemporaryRunInBackgroundFlag()
        {
            SessionState.EraseBool(SessionKeyRunInBgOverridden);
            SessionState.EraseBool(SessionKeyPrevRunInBg);
        }

        public static (bool restored, bool current) RestoreRunInBackgroundIfOverridden()
        {
            if (!IsRunInBackgroundOverridden)
            {
                return (false, Application.runInBackground);
            }

            bool prev = SessionState.GetBool(SessionKeyPrevRunInBg, false);
            Application.runInBackground = prev;
            ClearTemporaryRunInBackgroundFlag();
            return (true, Application.runInBackground);
        }

        private static int ClampInterval(int intervalMs)
        {
            if (intervalMs < MinIntervalMs) return MinIntervalMs;
            if (intervalMs > MaxIntervalMs) return MaxIntervalMs;
            return intervalMs;
        }

        private static void StartTicking(int intervalMs)
        {
            HookUpdate();
            lock (TimerLock)
            {
                _timer?.Dispose();
                _timer = new Timer(OnTimerTick, null, intervalMs, intervalMs);
            }
        }

        private static void StopTimer()
        {
            lock (TimerLock)
            {
                _timer?.Dispose();
                _timer = null;
            }
            Interlocked.Exchange(ref _pumpPending, 0);
        }

        private static void HookUpdate()
        {
            if (_updateHooked) return;
            _updateHooked = true;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void UnhookUpdate()
        {
            if (!_updateHooked) return;
            _updateHooked = false;
            EditorApplication.update -= OnEditorUpdate;
        }

        private static void OnEditorUpdate()
        {
            if (!_enabled || _isReloading) return;

            if (EditorApplication.isPlaying && !EditorApplication.isPaused)
            {
                NudgePlayerLoop();
            }
        }

        private static void OnTimerTick(object _)
        {
            if (!_enabled || _isReloading) return;

            // Avoid flooding the main thread queue if Unity is temporarily busy.
            if (Interlocked.CompareExchange(ref _pumpPending, 1, 0) != 0)
            {
                return;
            }

            NudgePlayerLoop();

            if (_mainThreadContext == null)
            {
                Interlocked.Exchange(ref _pumpPending, 0);
                return;
            }

            try
            {
                _mainThreadContext.Post(_ =>
                {
                    Interlocked.Exchange(ref _pumpPending, 0);
                    if (!_enabled || _isReloading) return;

                    try
                    {
                        if (!EditorApplication.isCompiling && !EditorApplication.isUpdating)
                        {
                            EditorApplication.QueuePlayerLoopUpdate();
                            long count = Interlocked.Increment(ref _pumpCount);
                            if (_persist)
                            {
                                SessionState.SetInt(
                                    SessionKeyAutoTickPumpCount,
                                    (int)Math.Min(count, int.MaxValue));
                            }
                        }
                    }
                    catch
                    {
                        // Best-effort pump only.
                    }
                }, null);
            }
            catch
            {
                Interlocked.Exchange(ref _pumpPending, 0);
            }
        }

        private static void NudgePlayerLoop()
        {
            try
            {
                EditorApplication.QueuePlayerLoopUpdate();
            }
            catch
            {
                // Best-effort only.
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            _isReloading = true;
            StopTimer();
            UnhookUpdate();

            if (_enabled && !_persist)
            {
                SessionState.EraseBool(SessionKeyAutoTickEnabled);
                SessionState.EraseInt(SessionKeyAutoTickIntervalMs);
                SessionState.EraseBool(SessionKeyAutoTickPersist);
                SessionState.EraseInt(SessionKeyAutoTickPumpCount);
            }
        }

        private static void OnEditorQuitting()
        {
            _isReloading = true;
            StopTimer();
            UnhookUpdate();
            RestoreRunInBackgroundIfOverridden();
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                if (IsRunInBackgroundOverridden)
                {
                    Application.runInBackground = true;
                }
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                RestoreRunInBackgroundIfOverridden();
            }
        }
    }
}
