using System;
using System.Windows.Forms;

namespace PetitPlanetTool
{
    /// <summary>
    /// 不响应鼠标滚轮的 TrackBar：滚轮不会调整数值，而是把滚轮消息转发给父容器继续滚动页面。
    /// </summary>
    internal class NoWheelTrackBar : TrackBar
    {
        private const int WM_MOUSEWHEEL = 0x020A;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEWHEEL)
            {
                // 不调用 base（不调整数值），把滚轮消息转发给父容器
                if (Parent != null)
                {
                    Native.SendMessage(Parent.Handle, (uint)m.Msg, m.WParam, m.LParam);
                    return;
                }
            }
            base.WndProc(ref m);
        }
    }
}
