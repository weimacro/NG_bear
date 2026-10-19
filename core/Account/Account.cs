using System;

namespace NG_bear.core.Account
{
    // 一条账号记录（登录用的账号 / 密码 / 用户自己起的备注名）
    public class Account
    {
        // 唯一标识：删除或更新时用它定位，创建时自动生成
        public Guid Id { get; set; } = Guid.NewGuid();

        // 登录用的账号
        public string AccountName { get; set; } = string.Empty;

        // 登录密码
        public string Password { get; set; } = string.Empty;

        // 备注名：用户自己起，用来区分不同账号，比如“主号”“小号”
        public string DisplayName { get; set; } = string.Empty;

        // 排序序号：数字越小越靠前。新建时放到最后
        public int Order { get; set; }
    }
}
