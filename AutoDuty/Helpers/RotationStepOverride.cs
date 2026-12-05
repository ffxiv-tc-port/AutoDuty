using System.Collections.Generic;

namespace AutoDuty.Helpers;

/// <summary>
/// 路徑 <c>Rotation OFF</c> 暫時把「自動管理連段插件狀態」寫成 false 的帳；<c>Rotation ON</c> 或停止時全部還原一次。
/// 只記 OFF 那一刻設定是開的那幾份（使用者本來就關著＝不碰、也不記）。
/// </summary>
/// <remarks>純邏輯、不碰 Dalamud；讀寫設定與存檔換值由呼叫端做。</remarks>
internal sealed class RotationStepOverride<TTarget> where TTarget : class
{
    private readonly List<TTarget> _targets = [];

    internal bool Pending => _targets.Count > 0;

    /// <summary>回 true＝呼叫端現在要把 <paramref name="target"/> 的設定寫成 false（並登記存檔換值）。</summary>
    internal bool BeginOff(TTarget target, bool currentValue)
    {
        if (!currentValue)
            return false;
        if (!_targets.Contains(target))
            _targets.Add(target);
        return true;
    }

    /// <summary>不還原、直接把 <paramref name="target"/> 從帳上拿掉（別處要把這格真的改成 false 時用）。回 true＝原本有記帳。</summary>
    internal bool Forget(TTarget target) => _targets.Remove(target);

    /// <summary>取出要寫回 true 的那幾份並清帳；沒記帳回空陣列。</summary>
    internal TTarget[] End()
    {
        TTarget[] targets = [.. _targets];
        _targets.Clear();
        return targets;
    }
}
