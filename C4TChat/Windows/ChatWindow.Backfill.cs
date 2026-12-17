using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using C4TChat.Services;
using Dalamud.Bindings.ImGui;

namespace C4TChat.Windows;

internal sealed partial class ChatWindow
{
    private const int BackfillLiveStep = 150;
    private const int BackfillMaxDaysPerLoad = 5;
    private const int BackfillRawTarget = 600;
    private const int BackfillMaxExtra = 2400;
    private const int BackfillMaxOlderChunk = 150;
    private static readonly TimeSpan BackfillUnloadDelay = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan BackfillCooldown = TimeSpan.FromMilliseconds(400);

    private string backfillViewKey = string.Empty;
    private int backfillExtraLive;
    private readonly List<ChatLogEntry> backfillOlder = new();
    private string? backfillNextDate;
    private bool backfillExhausted;
    private DateTime? backfillAtBottomSince;
    private DateTime backfillNextAllowed;
    private readonly List<ChatLogEntry> backfillPending = new();
    private Task<BackfillResult>? backfillTask;
    private string backfillTaskViewKey = string.Empty;
    private DateTime backfillTaskCutoff;
    private long? lastFirstVisibleSequence;
    private string lastFirstVisibleViewKey = string.Empty;

    private sealed record BackfillResult(List<ChatLogEntry> Entries, string? LastDate, bool End);

    private bool BackfillActive => backfillExtraLive > 0 || backfillOlder.Count > 0 || backfillPending.Count > 0;

    private bool BackfillLimitReached => backfillExtraLive + backfillOlder.Count >= BackfillMaxExtra;

    private void ResetBackfill()
    {
        backfillExtraLive = 0;
        backfillOlder.Clear();
        backfillPending.Clear();
        backfillNextDate = null;
        backfillExhausted = false;
        backfillAtBottomSince = null;
        backfillTask = null;
    }

    private void PrepareBackfill(string viewKey, bool canBackfill, bool atBottom, Func<ChatLogEntry, bool> matches)
    {
        if (!canBackfill || viewKey != backfillViewKey)
        {
            ResetBackfill();
            backfillViewKey = canBackfill ? viewKey : string.Empty;
            return;
        }

        ApplyCompletedBackfill(viewKey, matches);

        if (!BackfillActive)
        {
            backfillAtBottomSince = null;
            return;
        }

        if (atBottom && stickToBottom)
        {
            backfillAtBottomSince ??= DateTime.Now;
            if (DateTime.Now - backfillAtBottomSince.Value > BackfillUnloadDelay)
            {
                ResetBackfill();
            }
        }
        else
        {
            backfillAtBottomSince = null;
        }
    }

    private void ApplyCompletedBackfill(string viewKey, Func<ChatLogEntry, bool> matches)
    {
        if (backfillTask is not { IsCompleted: true } task)
        {
            return;
        }

        backfillTask = null;
        if (!task.IsCompletedSuccessfully || backfillTaskViewKey != viewKey)
        {
            return;
        }

        var result = task.Result;
        var matching = new List<ChatLogEntry>();
        foreach (var entry in result.Entries)
        {
            if (entry.Timestamp < backfillTaskCutoff && matches(entry))
            {
                matching.Add(entry);
            }
        }

        backfillNextDate = result.LastDate ?? backfillNextDate;
        backfillExhausted = result.End;
        if (matching.Count == 0)
        {
            return;
        }

        var baseSequence = nextPreloadSequence - matching.Count + 1;
        for (var i = 0; i < matching.Count; i++)
        {
            matching[i].Sequence = baseSequence + i;
        }

        nextPreloadSequence = baseSequence - 1;
        backfillPending.InsertRange(0, matching);
    }

    private bool ReleasePendingBackfill()
    {
        if (backfillPending.Count == 0)
        {
            return false;
        }

        var take = Math.Min(BackfillMaxOlderChunk, backfillPending.Count);
        var start = backfillPending.Count - take;
        backfillOlder.InsertRange(0, backfillPending.GetRange(start, take));
        backfillPending.RemoveRange(start, take);
        return true;
    }

    private void RequestBackfill(string viewKey, bool reachedOldestLive, DateTime oldestShown)
    {
        var now = DateTime.Now;
        if (now < backfillNextAllowed || backfillTask != null || BackfillLimitReached)
        {
            return;
        }

        backfillNextAllowed = now + BackfillCooldown;
        backfillViewKey = viewKey;
        if (!reachedOldestLive)
        {
            backfillExtraLive += BackfillLiveStep;
            return;
        }

        if (ReleasePendingBackfill() || backfillExhausted)
        {
            return;
        }

        var cutoff = backfillOlder.Count > 0 ? backfillOlder[0].Timestamp : oldestShown;
        var startDate = cutoff.ToString("yyyy-MM-dd");
        var strictlyBefore = backfillNextDate;
        backfillTaskViewKey = viewKey;
        backfillTaskCutoff = cutoff;
        var chatLog = plugin.ChatLog;
        backfillTask = Task.Run(() =>
        {
            var dates = chatLog.GetAvailableLogDates();
            var days = new List<IReadOnlyList<ChatLogEntry>>();
            var collectedCount = 0;
            string? lastDate = null;
            var tried = 0;
            var end = true;
            foreach (var date in dates)
            {
                if (strictlyBefore != null ? string.CompareOrdinal(date, strictlyBefore) >= 0 : string.CompareOrdinal(date, startDate) > 0)
                {
                    continue;
                }

                if (tried >= BackfillMaxDaysPerLoad || collectedCount >= BackfillRawTarget)
                {
                    end = false;
                    break;
                }

                tried++;
                var day = chatLog.LoadHistoryFile(date);
                days.Add(day);
                collectedCount += day.Count;
                lastDate = date;
            }

            var collected = new List<ChatLogEntry>(collectedCount);
            for (var d = days.Count - 1; d >= 0; d--)
            {
                collected.AddRange(days[d]);
            }

            return new BackfillResult(collected, lastDate, end);
        });
    }

    private static void ShiftLogFrame(float delta)
    {
        if (MathF.Abs(delta) < 0.01f)
        {
            return;
        }

        var window = ImGuiP.GetCurrentWindow();
        var oldScroll = window.Scroll.Y;
        var newScroll = MathF.Max(0f, oldScroll + delta);
        var applied = newScroll - oldScroll;
        window.Scroll.Y = newScroll;
        ref var dc = ref window.DC;
        dc.CursorPos.Y -= applied;
        dc.CursorPosPrevLine.Y -= applied;
        dc.CursorStartPos.Y -= applied;
        dc.CursorMaxPos.Y -= applied;
    }

    private void DrawBackfillHint()
    {
        string? text = null;
        if (backfillTask != null)
        {
            text = Loc.T("ChatLog.LoadingOlder");
        }
        else if (ImGui.GetScrollY() < 4f && BackfillLimitReached)
        {
            text = Loc.T("ChatLog.BackfillLimit");
        }
        else if (ImGui.GetScrollY() < 4f && backfillExhausted && backfillPending.Count == 0)
        {
            text = Loc.T("ChatLog.NoOlderMessages");
        }

        if (text == null)
        {
            return;
        }

        var windowPos = ImGui.GetWindowPos();
        var size = ImGui.CalcTextSize(text);
        var pad = new Vector2(10f, 4f);
        var pos = new Vector2(windowPos.X + ((ImGui.GetWindowWidth() - size.X) / 2f), windowPos.Y + 6f);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos - pad, pos + size + pad, ImGui.GetColorU32(ImGuiCol.WindowBg, 0.92f), 8f);
        drawList.AddText(pos, ImGui.GetColorU32(ImGuiCol.TextDisabled), text);
    }
}
