using System;
using System.Collections.Generic;
using System.Linq;

namespace NG_bear.core.Automation
{
    /// <summary>
    /// 配方：一组按顺序执行的步骤（例如「填账号 → 填密码」）。
    /// 以后的材料循环也是一张配方（登录 → 进图 → 走点 → 采集 → 存仓 → 循环），
    /// 业务代码只组合步骤，不再手写整段流程与重试。
    /// </summary>
    public sealed class Recipe
    {
        private readonly IAutomationStep[] _steps;

        public Recipe(string name, params IAutomationStep[] steps)
        {
            Name = name;
            _steps = steps ?? Array.Empty<IAutomationStep>();
        }

        public string Name { get; }

        public IReadOnlyList<IAutomationStep> Steps => _steps;

        /// <summary>至少要有一个步骤的配方才允许执行。</summary>
        public bool IsValid => _steps.Length > 0;
    }

    /// <summary>配方执行结果：失败时能说出是哪一步失败（用于日志与失败原因）。</summary>
    public readonly struct StepRunResult
    {
        public StepRunResult(StepOutcome outcome, string? failedStepName)
        {
            Outcome = outcome;
            FailedStepName = failedStepName;
        }

        public StepOutcome Outcome { get; }
        public string? FailedStepName { get; }
        public bool Succeeded => Outcome == StepOutcome.Success;

        public static StepRunResult Success => new(StepOutcome.Success, null);
        public static StepRunResult Aborted(string? step) => new(StepOutcome.Aborted, step);
        public static StepRunResult Failed(string? step) => new(StepOutcome.Failed, step);
    }

    /// <summary>
    /// 步骤执行器：按顺序跑配方，遇到失败/中止立即停下并记录原因。
    /// 不在这里做重试：重试属于步骤自己的业务（例如填框失败要换输入策略），避免两层重试互相干扰。
    /// </summary>
    public sealed class StepRunner
    {
        private readonly Logging.ILogService _logService;

        public StepRunner(Logging.ILogService logService)
        {
            _logService = logService;
        }

        public StepRunResult Run(Recipe recipe, IAutomationContext context,
            System.Threading.CancellationToken token = default)
        {
            if (recipe == null || !recipe.IsValid)
                return StepRunResult.Failed(null);

            foreach (IAutomationStep step in recipe.Steps)
            {
                if (token.IsCancellationRequested)
                    return StepRunResult.Aborted(step.Name);

                if (context.IsAborted)
                    return StepRunResult.Aborted(step.Name);

                StepOutcome outcome;
                try
                {
                    outcome = step.Execute(context, token);
                }
                catch (Exception ex)
                {
                    _logService.Error("自动化", $"步骤「{step.Name}」异常：{ex.Message}");
                    return StepRunResult.Failed(step.Name);
                }

                if (outcome == StepOutcome.Success) continue;

                _logService.Detail("自动化",
                    $"配方「{recipe.Name}」在步骤「{step.Name}」{(outcome == StepOutcome.Aborted ? "被中止" : "失败")}");
                return outcome == StepOutcome.Aborted
                    ? StepRunResult.Aborted(step.Name)
                    : StepRunResult.Failed(step.Name);
            }

            _logService.Detail("自动化", $"配方「{recipe.Name}」执行完成（{recipe.Steps.Count} 步）");
            return StepRunResult.Success;
        }
    }
}
