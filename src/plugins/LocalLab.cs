using System;

namespace Oxide.Plugins
{
    [Info("LocalLab", "Codex", "0.1.1")]
    [Description("Smoke test for the local Carbon hot-reload workflow.")]
    public class LocalLab : RustPlugin
    {
        private void Init()
        {
            Puts("LocalLab 0.1.1 loaded by Carbon hot reload.");
        }

        private void OnPlayerConnected(BasePlayer player)
        {
            timer.Once(2f, () =>
            {
                if (player != null && player.IsConnected)
                {
                    player.ChatMessage("<color=#7CFF7C>LocalLab 已加载。</color> 输入 <color=#FFD479>/lab</color> 测试热重载。");
                }
            });
        }

        [ChatCommand("lab")]
        private void LabCommand(BasePlayer player, string command, string[] args)
        {
            player.ChatMessage($"<color=#7CFF7C>LocalLab 0.1.1</color> · {DateTime.Now:HH:mm:ss} · Carbon 热重载正常");
        }
    }
}
