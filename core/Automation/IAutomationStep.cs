using System.Threading;

namespace NG_bear.core.Automation
{
    /// <summary>一个自动化步骤的执行结果。</summary>
    public enum StepOutcome
    {
        Success = 0,
        Failed,
        Aborted,
    }

    /// <summary>
    /// 自动化步骤：任务脚本最小执行单元。
    /// 一个步骤只做一件事（点击、填一个框、开一个界面），失败原因交给 <see cref="StepRunner"/> 统一记录。
    /// </summary>
    public interface IAutomationStep
    {
        string Name { get; }

        StepOutcome Execute(IAutomationContext context, CancellationToken token);
    }

    /// <summary>步骤运行时能拿到的东西：目标窗口 + 动作/校验器 + 日志 + 急停判断。</summary>
    public interface IAutomationContext
    {
        IntPtr Window { get; }

        ActionKit Actions { get; }

        Verifier Verifier { get; }

        Logging.ILogService Log { get; }

        /// <summary>调用方要求中止（切换超时 / 用户停止 / 全局急停）。</summary>
        bool IsAborted { get; }
    }
}
