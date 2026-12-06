using System;

namespace AutoDuty.Helpers;

/// <summary>
/// 向 YesAlready 押壓制租約的狀態機（取得、續約、交回、退回舊開關），純邏輯、不碰 Dalamud。
/// </summary>
/// <remarks>
/// 契約：傳進來的 IPC 委派<b>呼叫失敗要擲例外</b>（不包 SafeWrapper），這裡才分得出「回 false」和「沒叫到」。
/// 🔴 只有呼叫真的成功才記成已壓住：YesAlready 重新載入的空窗內叫不到，保留原租約、稍後再試；
/// 它重載會交接原租約，所以回來後先拿原租約續約。
/// </remarks>
internal sealed class YesAlreadyLeaseKeeper(
    Func<bool> providerLoaded,
    Func<string, int, Guid> acquire,
    Func<Guid, int, bool> renew,
    Func<Guid, bool> release,
    Action<bool> setPluginEnabled,
    Action restoreLegacy,
    Func<long> now,
    Action<string> log)
{
    internal const string LeaseOwner = "AutoDuty";

    /// <summary>每次取得／續約要求的租期（5 分鐘）＝提供端的硬性上限；提供端是夾值不是拒絕，不可以要更多。</summary>
    internal const int LeaseMilliseconds = 300_000;

    /// <summary>續約間隔（30 秒）：要連續漏掉 9 次心跳租約才會真的過期。</summary>
    internal const int RenewIntervalMilliseconds = 30_000;

    /// <summary>叫不到 YesAlready（重新載入空窗、或還沒壓住）時的重試間隔。</summary>
    internal const int RetryMilliseconds = 3_000;

    /// <summary>由 <see cref="Engage"/>／<see cref="Disengage"/> 驅動：我們認為現在應該壓著。</summary>
    internal bool Suppressing { get; private set; }

    /// <summary>目前持有的租約；<see cref="Guid.Empty"/>＝沒有（想壓但還沒壓住時也是）。</summary>
    internal Guid Lease { get; private set; }

    /// <summary>
    /// 真的寫過 <c>SetPluginEnabled(false)</c>。解除時要寫回使用者的開關；一旦走了就不再升級成租約，
    /// 否則解除時只放開租約、開關永遠關著。
    /// </summary>
    internal bool LegacyEngaged { get; private set; }

    internal long NextAttemptAt { get; private set; }

    private bool _unreachableNoted;

    internal bool HoldsLease => Suppressing && !LegacyEngaged && Lease != Guid.Empty;

    /// <summary>請 YesAlready 讓開。冪等；這一輪壓不住就交給 <see cref="Tick"/> 重試。</summary>
    internal void Engage()
    {
        if (Suppressing)
            return;

        Suppressing = true;
        _unreachableNoted = false;

        if (TryAcquire())
            return;

        log("[AutoDuty] YesAlready 沒有壓制租約端點（沒安裝或版本太舊），退回舊的開關寫入");
        if (!TryLegacy())
            ScheduleRetry("退回舊的開關寫入也沒叫到 YesAlready");
    }

    /// <summary>解除。冪等。</summary>
    internal void Disengage()
    {
        Suppressing = false;
        ReleaseLease();

        if (LegacyEngaged)
        {
            LegacyEngaged = false;
            restoreLegacy();
        }
    }

    /// <summary>續約心跳；每幀呼叫，內部自行節流。</summary>
    internal void Tick()
    {
        if (!Suppressing || LegacyEngaged)
            return;

        if (now() < NextAttemptAt)
            return;

        if (!SafeLoaded())
        {
            ScheduleRetry(Lease == Guid.Empty
                ? "YesAlready 沒有在載入中（可能正在重新載入），還沒壓住它"
                : $"YesAlready 沒有在載入中（可能正在重新載入），保留壓制租約 {Lease}");
            return;
        }

        NextAttemptAt = now() + RenewIntervalMilliseconds;

        if (Lease != Guid.Empty)
        {
            bool alive;
            try
            {
                alive = renew(Lease, LeaseMilliseconds);
            }
            catch
            {
                ScheduleRetry($"續約 YesAlready 壓制租約 {Lease} 時叫不到它，保留這把");
                return;
            }

            if (alive)
            {
                if (_unreachableNoted)
                    log($"[AutoDuty] YesAlready 回來了，壓制租約 {Lease} 續約成功");
                _unreachableNoted = false;
                return;
            }

            log($"[AutoDuty] YesAlready 壓制租約 {Lease} 已經不在了，重新取得一把");
            Lease = Guid.Empty;
        }

        if (TryAcquire())
            return;

        log("[AutoDuty] 重新取得 YesAlready 壓制租約失敗，退回舊的開關寫入");
        if (!TryLegacy())
            ScheduleRetry("退回舊的開關寫入也沒叫到 YesAlready");
    }

    /// <summary>按「別的插件也會按」的窗之前當場確認租約還活著（順便續約）。回 false＝不准按。</summary>
    internal bool Confirm()
    {
        if (!HoldsLease)
            return false;

        bool alive;
        try
        {
            alive = renew(Lease, LeaseMilliseconds);
        }
        catch
        {
            alive = false;
        }

        if (alive)
            return true;

        log($"[AutoDuty] 按窗前確認 YesAlready 壓制租約 {Lease} 已經不在了，這次不按");
        NextAttemptAt = 0;
        return false;
    }

    private bool SafeLoaded()
    {
        try
        {
            return providerLoaded();
        }
        catch
        {
            return false;
        }
    }

    private bool TryAcquire()
    {
        Guid lease;
        try
        {
            lease = acquire(LeaseOwner, LeaseMilliseconds);
        }
        catch
        {
            lease = Guid.Empty;
        }

        if (lease == Guid.Empty)
            return false;

        Lease = lease;
        _unreachableNoted = false;
        NextAttemptAt = now() + RenewIntervalMilliseconds;
        log($"[AutoDuty] 已向 YesAlready 取得壓制租約 {lease}（{LeaseMilliseconds} 毫秒）");
        return true;
    }

    /// <summary>回 true＝<c>SetPluginEnabled(false)</c> 真的送到了。</summary>
    private bool TryLegacy()
    {
        try
        {
            setPluginEnabled(false);
        }
        catch
        {
            return false;
        }

        LegacyEngaged = true;
        return true;
    }

    private void ScheduleRetry(string reason)
    {
        NextAttemptAt = now() + RetryMilliseconds;
        if (_unreachableNoted)
            return;
        _unreachableNoted = true;
        log($"[AutoDuty] {reason}，每 {RetryMilliseconds} 毫秒再試一次（期間不按別的插件也會按的窗）");
    }

    /// <summary>交回租約（沒有就什麼都不做）。先清欄位再送出：送出途中擲例外的話手上這把也已經是廢的了。</summary>
    private void ReleaseLease()
    {
        if (Lease == Guid.Empty)
            return;

        var lease = Lease;
        Lease = Guid.Empty;

        try
        {
            release(lease);
        }
        catch
        {
            // 交不回去也不要緊：提供端會讓它自行逾時。
        }

        log($"[AutoDuty] 已交回 YesAlready 壓制租約 {lease}");
    }
}
