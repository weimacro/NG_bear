using System.Collections.Generic;
using System.IO;
using OpenCvSharp;
using Xunit;

namespace NG_bear.Tests;

/// <summary>
/// 模板自检：发布资源里的每张模板都能加载、尺寸有效，关键模板尺寸未被误替换。
/// 只读取 AppContext.BaseDirectory/Assets/Templates，不依赖游戏窗口或真实帧。
/// </summary>
public sealed class TemplateSelfCheckTests
{
    private static string TemplateRoot
        => Path.Combine(AppContext.BaseDirectory, "Assets", "Templates");

    [Fact]
    public void AllTemplates_LoadWithValidDimensions()
    {
        Assert.True(Directory.Exists(TemplateRoot), $"模板目录不存在：{TemplateRoot}");

        string[] files = Directory.GetFiles(TemplateRoot, "*.png", SearchOption.AllDirectories);
        Assert.True(files.Length >= 15, $"模板数量异常：{files.Length}");

        foreach (string path in files)
        {
            using Mat image = Cv2.ImRead(path, ImreadModes.Unchanged);
            Assert.False(image.Empty(), $"模板加载失败：{path}");
            Assert.InRange(image.Width, 1, 512);
            Assert.InRange(image.Height, 1, 512);
            Assert.InRange(image.Channels(), 1, 4);
        }
    }

    [Fact]
    public void CriticalTemplates_HaveExpectedDimensions()
    {
        var expected = new Dictionary<string, (int Width, int Height)>
        {
            ["in_world/bag_open_template.png"] = (168, 45),
            ["in_world/chat_closed_template.png"] = (38, 30),
            ["in_world/chat_open_template.png"] = (19, 19),
            ["in_world/chest_template.png"] = (127, 41),
            ["in_world/fps_label.png"] = (23, 16),
            ["in_world/furnace_template.png"] = (82, 41),
            ["in_world/map_open_template.png"] = (317, 48),
            ["in_world/ping_label.png"] = (32, 17),
            ["in_world/world_hud_template.png"] = (38, 42),
            ["login_flow/character_login_template.png"] = (103, 25),
            ["login_flow/login_anchor_template.png"] = (42, 24),
            ["login_flow/login_button_template.png"] = (25, 25),
            ["login_flow/password_template.png"] = (17, 73),
            ["login_flow/server_select_template.png"] = (157, 28),
            ["login_flow/username_template.png"] = (17, 74),
        };

        foreach (var pair in expected)
        {
            string path = Path.Combine(TemplateRoot, pair.Key);
            using Mat image = Cv2.ImRead(path, ImreadModes.Unchanged);
            Assert.False(image.Empty(), $"关键模板缺失或加载失败：{pair.Key}");
            Assert.Equal(pair.Value.Width, image.Width);
            Assert.Equal(pair.Value.Height, image.Height);
        }
    }
}
