using Dalamud.Game.ClientState.Objects.Types;
using ECommons.DalamudServices;
using System;
using System.Collections.Generic;
using System.Globalization;
using CsGameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using CsObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;
using CsTreasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;

namespace AutoDuty.Helpers
{
    // 本檔假設與契約：
    // - 撿寶箱「已開」判斷的影子比對：舊＝不看已開旗標（2 米內最近的寶箱就互動），新＝略過 Treasure.Flags 已開的寶箱。
    //   兩者只在「舊判法選到的寶箱已開」時不同 ⇒ 只在那時寫一行 Information，同一個寶箱只寫一次。
    // - 只記紀錄、不改行為；只在框架執行緒、選到寶箱的同一幀呼叫，不保存物件或指標。
    // - 出錯就吞掉並停用（呼叫端在每幀路徑上）。
    internal static class TreasureOpenShadow
    {
        private const int LoggedCapacity = 256;
        private static readonly HashSet<ulong> Logged = [];
        private static bool _disabled;

        internal static void Compare(IGameObject picked, List<IGameObject> coffers)
        {
            if (_disabled)
                return;
            try
            {
                if (!TryRead(picked, out var flags, out var state) || !IsOpened(flags))
                    return;
                if (Logged.Count >= LoggedCapacity)
                    Logged.Clear();
                if (!Logged.Add(picked.GameObjectId))
                    return;

                IGameObject? alternative = null;
                foreach (var c in coffers)
                {
                    if (c.GameObjectId == picked.GameObjectId || ObjectHelper.GetDistanceToPlayer(c) >= 2)
                        continue;
                    if (TryRead(c, out var f, out _) && !IsOpened(f))
                    {
                        alternative = c;
                        break;
                    }
                }
                var newChoice = alternative == null
                    ? "這一幀不互動"
                    : $"改選 DataId {alternative.BaseId}（物件 {alternative.GameObjectId:X}）";
                var p = picked.Position;
                Svc.Log.Information(string.Create(CultureInfo.InvariantCulture,
                    $"[TreasureShadow] 撿寶箱的已開判斷不一致（只記紀錄、不改行為）：選到的寶箱 DataId {picked.BaseId}（物件 {picked.GameObjectId:X}）位置 ({p.X:F1}, {p.Y:F1}, {p.Z:F1}) 已開（Flags=0x{flags:X2} State={state}）；舊判法不看已開旗標、照樣互動，新判法會略過它並{newChoice}"));
            }
            catch (Exception ex)
            {
                _disabled = true;
                Svc.Log.Information($"[TreasureShadow] 撿寶箱的已開影子比對出錯，本次載入停用（不影響撿寶箱）：{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static bool IsOpened(byte flags) => (flags & (byte)CsTreasure.TreasureFlags.Opened) != 0;

        private static unsafe bool TryRead(IGameObject o, out byte flags, out byte state)
        {
            flags = state = 0;
            var obj = (CsGameObject*)o.Address;
            if (obj == null || obj->ObjectKind != CsObjectKind.Treasure)
                return false;
            var treasure = (CsTreasure*)obj;
            flags = (byte)treasure->Flags;
            state = (byte)treasure->State;
            return true;
        }
    }
}
