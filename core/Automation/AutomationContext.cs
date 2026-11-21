using NG_bear.core.Logging;
using System;

namespace NG_bear.core.Automation
{
    /// <summary>自动化步骤的默认上下文实现。</summary>
    public sealed class AutomationContext : IAutomationContext
    {
        private readonly Func<bool>? _aborted;

        public AutomationContext(
            IntPtr window,
            ActionKit actions,
            Verifier verifier,
            ILogService log,
            Func<bool>? aborted = null)
        {
            Window = window;
            Actions = actions;
            Verifier = verifier;
            Log = log;
            _aborted = aborted;
        }

        public IntPtr Window { get; }
        public ActionKit Actions { get; }
        public Verifier Verifier { get; }
        public ILogService Log { get; }
        public bool IsAborted => _aborted?.Invoke() ?? false;
    }
}
