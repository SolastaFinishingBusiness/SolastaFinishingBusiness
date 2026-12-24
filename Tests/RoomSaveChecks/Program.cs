using System;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.RoomSaveQueue.Decision;

static void Check(bool ok, string name)
{
    if (!ok)
    {
        throw new InvalidOperationException(name);
    }
}

var queue = new RoomSaveQueue();
byte[] draft = [1];
Check(queue.Enqueue(draft, "A"), "first Save");
draft[0] = 2;
Check(queue.Peek()[0] == 1, "refusal retains immutable payload");
Check(!queue.Enqueue([1], "A"), "duplicate before delivery");
Check(queue.Enqueue(draft, "B") && queue.Enqueue([1], "A"), "rapid changes including reversal");
queue.Confirm();
Check(queue.Peek()[0] == 2, "second Save waits");
queue.Confirm();
Check(queue.Peek()[0] == 1, "reversal follows second Save");
queue.Confirm();
Check(!queue.Enqueue([1], "A"), "unchanged Save after delivery");
queue.Clear();
Check(queue.Enqueue([1], "A"), "new room seeds even when settings match");

const string stage = "A:new:hash";
const string ready = "ready:" + stage;
var done = RoomSaveQueue.CompletionReceipt("A", true);
var waiting = RoomSaveQueue.CompletionReceipt("A", false);
Check(done == "done:A", "completion identifies the applied revision");
Check(RoomSaveQueue.CompletionReceipt(null, true) == "wait:", "reset before the first revision");
Check(RoomSaveQueue.Evaluate(stage, [done, waiting], false) == Wait, "reset during deferred conversion");
Check(RoomSaveQueue.Evaluate(stage, [ready, waiting], false) == Wait, "reset withdraws stale readiness");
Check(RoomSaveQueue.Evaluate(stage, [done, waiting], true) == Wait, "failed conversion cannot confirm");
Check(RoomSaveQueue.Evaluate(stage, [], false) == Wait, "no participants");
Check(RoomSaveQueue.Evaluate(stage, [ready, null], false) == Wait, "missing acknowledgement");
const string survey = "A:?survey:hash";
const string available = "ready:" + survey;
Check(RoomSaveQueue.Evaluate(survey, [available, "busy:" + survey], false) == Wait, "existing level-up");
Check(RoomSaveQueue.Evaluate(survey, [done, available], false) == Disagreement, "split during survey");
Check(RoomSaveQueue.Evaluate(stage, [done, "busy:" + stage], false) == Retry, "busy before split check");
Check(RoomSaveQueue.Evaluate(stage, [ready, "failed:" + stage], false) == Failed, "failed reservation");
Check(RoomSaveQueue.Evaluate(stage, [done, "failed:" + stage], true) == Failed, "failure after dispatch");
Check(RoomSaveQueue.Evaluate(stage, ["busy:" + stage, "failed:" + stage], false) == Failed,
    "a failure takes priority over a late opening");
Check(RoomSaveQueue.Evaluate(stage, [ready, "failed:" + survey], false) == Wait, "old failure ignored");
Check(RoomSaveQueue.HoldsLevelUp(stage, stage, "older", true), "final reservation");
Check(!RoomSaveQueue.HoldsLevelUp(stage, survey, "older", true), "retry releases hold");
Check(!RoomSaveQueue.HoldsLevelUp(stage, null, "older", true), "withdrawal releases hold");
Check(!RoomSaveQueue.HoldsLevelUp(null, stage, "older", true), "reset releases hold");
Check(RoomSaveQueue.HoldsLevelUp(stage, stage, "A", false), "conversion pending");
Check(!RoomSaveQueue.HoldsLevelUp(stage, stage, "A", true), "local completion releases hold");
Check(RoomSaveQueue.Evaluate(survey, [available, available], false) == Reserve, "survey cannot issue");
Check(RoomSaveQueue.Evaluate(stage, [available, ready], false) == Wait, "survey is not a reservation");
Check(RoomSaveQueue.Evaluate(stage, [ready, "busy:" + stage], false) == Retry, "late level-up wins");
Check(RoomSaveQueue.Evaluate(stage, [null, "busy:" + stage], false) == Retry, "release other players");
Check(RoomSaveQueue.Evaluate(stage, [ready, "busy:" + stage], true) == Wait, "issued Save stays ordered");
Check(RoomSaveQueue.Evaluate(stage, [ready, "ready:A:old:hash"], false) == Wait, "stale load");
Check(RoomSaveQueue.Evaluate(stage, [ready, ready], false) == Issue, "all ready after reset");
Check(RoomSaveQueue.Evaluate(stage, [ready, ready], true) == Wait, "never issue twice");
Check(RoomSaveQueue.Evaluate(stage, [ready, done], true) == Wait, "confirmation in flight");
Check(RoomSaveQueue.Evaluate(stage, [ready, done], false) == Disagreement, "partial application before reset");
Check(RoomSaveQueue.Evaluate(stage, [done, done], false) == Confirm, "all applied before reset");
Check(RoomSaveQueue.Evaluate(stage, [done], true) == Confirm, "departed participant");
Console.WriteLine("Room Save checks passed.");
