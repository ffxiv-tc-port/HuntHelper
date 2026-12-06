using Dalamud.Bindings.ImGui;

namespace HuntHelper.Utilities;

/// <summary>
/// 繪製途中擲例外時，把這一段推進去的 ImGui 狀態收回到進入前的深度（這版 ImGui 的 ErrorCheckEndFrameRecover 關著，沒有別人收）。
/// 契約：只收比 <see cref="Capture"/> 當下更深的部分，不會彈過頭；順序比照 ImGui 的 ErrorCheckEndWindowRecover：
/// 表格、分頁列、群組 → End／EndChild／EndPopup → 最後樣式與字型。每個迴圈都有次數上限，收不動就放手。
/// </summary>
internal static unsafe class ImGuiRecovery
{
    internal readonly record struct Depths(int Window, int Color, int StyleVar, int Font);

    private const int MaxSteps = 64;

    public static Depths Capture()
    {
        var ctx = ImGui.GetCurrentContext();
        if (ctx.IsNull) return new Depths(-1, -1, -1, -1);
        return new Depths(ctx.CurrentWindowStack.Size, ctx.ColorStack.Size, ctx.StyleVarStack.Size, ctx.FontStack.Size);
    }

    public static void Unwind(Depths depths)
    {
        if (depths.Window < 0) return;
        var ctx = ImGui.GetCurrentContext();
        if (ctx.IsNull) return;

        for (var w = 0; w < MaxSteps && ctx.CurrentWindowStack.Size > depths.Window; w++)
        {
            var window = ctx.CurrentWindow;
            if (window.IsNull) break;

            for (var i = 0; i < MaxSteps && !ctx.CurrentTable.IsNull &&
                            (ctx.CurrentTable.OuterWindow.Handle == window.Handle || ctx.CurrentTable.InnerWindow.Handle == window.Handle); i++)
                ImGui.EndTable();

            for (var i = 0; i < MaxSteps && !ctx.CurrentTabBar.IsNull; i++)
                ImGui.EndTabBar();

            var stackData = ctx.CurrentWindowStack.Back;
            if (stackData != null)
            {
                var groupFloor = stackData->StackSizesOnBegin.SizeOfGroupStack;
                for (var i = 0; i < MaxSteps && ctx.GroupStack.Size > groupFloor; i++)
                    ImGui.EndGroup();
            }

            var flags = window.Flags;
            if ((flags & ImGuiWindowFlags.Popup) != 0) ImGui.EndPopup();
            else if ((flags & ImGuiWindowFlags.ChildWindow) != 0) ImGui.EndChild();
            else ImGui.End();
        }

        for (var i = 0; i < MaxSteps && ctx.ColorStack.Size > depths.Color; i++) ImGui.PopStyleColor();
        for (var i = 0; i < MaxSteps && ctx.StyleVarStack.Size > depths.StyleVar; i++) ImGui.PopStyleVar();
        for (var i = 0; i < MaxSteps && ctx.FontStack.Size > depths.Font; i++) ImGui.PopFont();
    }
}
