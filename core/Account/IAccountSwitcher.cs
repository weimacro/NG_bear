namespace NG_bear.core.Account
{
    public interface IAccountSwitcher
    {
        // 切换到指定账号：定位输入框 → 清空 → 输入账号密码
        // 返回 true 表示整个过程成功
        bool SwitchTo(Account account);

        // 最近一次失败的原因（成功时为空），用于界面给出可操作的提示
        string LastFailureReason { get; }
    }
}
