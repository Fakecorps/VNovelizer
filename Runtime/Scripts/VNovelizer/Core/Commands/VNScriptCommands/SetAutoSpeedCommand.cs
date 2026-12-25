using UnityEngine;
using System.Globalization;
using VNovelizer.Core.API;
using VNovelizer.Core.Commands.Meta;

namespace VNovelizer.Core.Commands
{
    [VNCommandMeta(VNCommandCategory.System,
        "设置自动播放换行间隔（秒，持久保存到全局设置）")]
    public class SetAutoSpeedCommand : VNCommand
    {
        [VNParam(0, "speed", VNParamType.Float, Min = 0.01f, Max = 2f, Default = "1",
            Description = "秒（0.01-2，越小换行越快）")]
        public override string CommandName { get { return "setautospeed"; } }

        public override bool Execute(string args)
        {
            if (!float.TryParse(args, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed) ||
                float.IsNaN(speed) || speed < 0.01f || speed > 2f)
            {
                Debug.LogError("[AutoSpeed] 换行间隔必须为 0.01 到 2 秒，请使用小数点。");
                return false;
            }
            VNAPI.SetAutoSpeed(speed);
            return true;
        }
    }
}
