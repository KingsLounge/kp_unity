using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using DG.Tweening;
using Newtonsoft.Json.Linq;
using UnityEngine;

// Local, offline regression checks. Run with Unity -batchmode -executeMethod KpCardDisplayRegression.Run.
public class KpCardEmptyRoster : PlayerManager
{
    public override List<Player> GetPlayingGamer() { return new List<Player>(); }
}
public static class KpCardDisplayRegression
{
    private static int checks;
    public static void Run()
    {
        if (WebSocketManager.defaultCli != null) throw new Exception("Run only in a fresh offline batch editor");
        var root = new GameObject("card-display-regression", typeof(RectTransform));
        root.hideFlags = HideFlags.HideAndDontSave;
        var mover = root.AddComponent<CardAnimationManager>();
        var from = Rect("from", root.transform);
        var destination = Rect("destination", root.transform);
        var temp = Rect("temporary", root.transform);
        var calls = 0; var cancels = 0;
        var field = typeof(CardAnimationManager).GetField("tweenAnis", BindingFlags.NonPublic | BindingFlags.Instance);
        var oldGid = MyStatus.gid;
        try
        {
            mover.CardMove(temp, from, destination, 0, .3f, () => calls++, cancelAction: () => cancels++);
            Check(mover.HasActiveMoves, "recovery waits while deal is active");
            var list = (IList)field.GetValue(mover);
            var animation = (CardAnimationManager.CardAni)list[0];
            animation.moveCore.Complete(true);
            Check(!mover.HasActiveMoves, "completed deal releases recovery");
            Check(calls == 1 && cancels == 0 && list.Count == 0, "normal completion once, no cancellation");
            mover.CardMove(temp, from, destination, 10, .3f, () => calls++, cancelAction: () => cancels++);
            animation = (CardAnimationManager.CardAni)list[0];
            mover.KillAnimations(); animation.Kill();
            Check(!mover.HasActiveMoves, "cancelled deal releases recovery");
            Check(calls == 1 && cancels == 1 && list.Count == 0, "cancel before start cleans once without handoff");
            mover.CardMove(temp, from, destination, 0, .3f, () => calls++);
            mover.KillAnimations();
            Check(calls == 2 && list.Count == 0, "legacy move callback preserved");
            mover.CardMove(temp, from, destination, 0, .3f, () => { throw new Exception("expected callback failure"); }, cancelAction: () => { throw new Exception("expected cancel failure"); });
            bool caught = false;
            try { mover.KillAnimations(); } catch (Exception) { caught = true; }
            Check(!caught && list.Count == 0, "failed callback cannot trap tracking loop");

            var manager = (HoldemCardManager)FormatterServices.GetUninitializedObject(typeof(HoldemCardManager));
            manager.playerManager = (KpCardEmptyRoster)FormatterServices.GetUninitializedObject(typeof(KpCardEmptyRoster));
            var draw = (IEnumerator)typeof(HoldemCardManager).GetMethod("GetUserCard", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(manager, new object[] { "owner", "5d,6s" });
            Check(!draw.MoveNext(), "empty roster exits safely instead of dividing by zero");
            MyStatus.gid = "owner";
            var state = new RoomStatus();
            state.EnterHand(10);
            state.ConfirmOwnCards(new[] { "**", "**" });
            Check(state.VisibleOwnCards == null, "masked cards ignored");
            state.ConfirmOwnCards(new[] { "5d", "6s" }, 10f);
            Check(state.TabCards(11.9f, 2f) == null && state.VisibleOwnCards != null, "tab waits for deal while data is ready");
            var reply = JObject.Parse("{\"gn\":10,\"players\":[{\"gid\":\"owner\",\"cards\":\",\"}]}");
            state.ApplyOwnSnapshot(reply, "owner");
            Check(state.VisibleOwnCards[1] == "6s", "pre-deal snapshot preserves draw");
            Check(state.TabCards(11f, 2f) == null && state.TabCards(12f, 2f) == state.VisibleOwnCards, "status preserves deal timing");
            state.FoldOwner();
            Check(state.TabCards(13f, 2f) == null, "delayed repaint respects fold");
            reply["players"][0]["cards"] = "5d,6s";
            state.ApplyOwnSnapshot(reply, "owner");
            Check(state.VisibleOwnCards == null, "late status cannot undo fold");
            state.EnterHand(11);
            state.ApplyOwnSnapshot(reply, "owner");
            Check(state.VisibleOwnCards == null, "old hand cannot repopulate");
            state.ConfirmOwnCards(new[] { "5d", "6s", "7c", "8h" });
            Check(state.VisibleOwnCards.Length == 4, "PLO supported");
            state.EndHand();
            state.ConfirmOwnCards(new[] { "5d", "6s" });
            Check(state.VisibleOwnCards == null, "ended hand stays hidden");
            typeof(HoldemCardManager).GetMethod("OnApplicationPause", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(manager, new object[] { false });
            Check((bool)typeof(HoldemCardManager).GetField("requireOwnCardSnapshot", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(manager), "resume requires server snapshot before restore");
            var info = (InfoManager)FormatterServices.GetUninitializedObject(typeof(InfoManager));
            var room = new RoomStatus { gtn = 100, gn = 10 };
            typeof(InfoManager).GetField("roomStatusDic", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(info, new Dictionary<long, RoomStatus> { [100] = room });
            var delivered = false;
            info.OnMessage += _ => delivered = true;
            var receive = typeof(InfoManager).GetMethod("WebSocketOnMessage", BindingFlags.NonPublic | BindingFlags.Instance);
            receive.Invoke(info, new object[] { new JObject {
                ["p"] = (int)PCProtocol.PC_HOLDEM_STATUS,
                ["c"] = new JObject { ["gtn"] = 100, ["gn"] = 9 }
            }.ToString() });
            Check(!delivered && room.gn == 10, "previous-hand snapshot blocked before UI subscribers");
            room.ConfirmOwnCards(new[] { "5d", "6s" });
            receive.Invoke(info, new object[] { new JObject {
                ["p"] = (int)PCProtocol.PC_HOLDEM_STATUS,
                ["c"] = new JObject { ["gtn"] = 100, ["gn"] = 10, ["room_command"] = (int)ROOM_COMMAND.playing,
                    ["flow"] = (int)POKER_FLOW.none }
            }.ToString() });
            Check(!delivered && room.VisibleOwnCards[0] == "5d", "late pre-deal status blocked before seat rebuild");
            receive.Invoke(info, new object[] { new JObject {
                ["p"] = (int)PCProtocol.PC_ROOM_COMMAND,
                ["c"] = new JObject { ["gtn"] = 100, ["gn"] = 11, ["command"] = (int)ROOM_COMMAND.start }
            }.ToString() });
            Check(delivered && room.gn == 11, "new hand identity recorded before UI subscribers");
            Debug.Log("KP_CARD_DISPLAY_REGRESSION_PASS: " + checks + " checks");
        }
        finally
        {
            MyStatus.gid = oldGid;
            mover.KillAnimations();
            UnityEngine.Object.DestroyImmediate(root);
        }
    }
    private static RectTransform Rect(string name, Transform parent)
    {
        var go = new GameObject(name, typeof(RectTransform)); go.transform.SetParent(parent, false);
        var rect = go.GetComponent<RectTransform>(); rect.sizeDelta = new Vector2(100, 150); return rect;
    }
    private static void Check(bool ok, string label) { if (!ok) throw new Exception("KP_CARD_DISPLAY_REGRESSION_FAIL: " + label); checks++; }
}
