using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Text;

namespace C4TChat.Services;

internal enum TestMessageKind
{
    WhisperIncoming,
    WhisperOutgoing,
    Say,
    OwnSay,
    Party,
    FreeCompany,
    Linkshell,
    CrossWorldLinkshell,
    Emote,
    Yell,
    Mention,
}

internal sealed class TestMessageService
{
    internal const string TestWorld = "Test";

    private static readonly string[] Names = { "Mira Sol", "Kael Dorn", "Lin Aster", "Yuna Vale" };

    private static readonly (string En, string De)[] ChatLines =
    {
        ("Hey, is anyone up for the dungeon later?", "Hey, hat später jemand Lust auf den Dungeon?"),
        ("I'm at the aetheryte in Limsa, come over!", "Ich bin am Ätheryten in Limsa, komm rüber!"),
        ("That glamour looks amazing on you.", "Das Outfit steht dir richtig gut."),
        ("Brb, grabbing a coffee.", "Bin kurz weg, hole mir einen Kaffee."),
        ("Who wants to join the housing tour tonight?", "Wer kommt heute Abend mit zur Housing-Tour?"),
        ("*leans against the railing and watches the sea*", "*lehnt sich ans Geländer und schaut aufs Meer*"),
        ("Ready check in five minutes!", "Bereitschaftscheck in fünf Minuten!"),
        ("Long text test: this message is intentionally a bit longer so you can see how line breaks, spacing and wrapping look in your current chat style.", "Test mit langem Text: Diese Nachricht ist absichtlich etwas länger, damit du siehst, wie Zeilenumbrüche, Abstände und Umbruch in deinem aktuellen Chat-Stil aussehen."),
    };

    private static readonly (string En, string De)[] WhisperLines =
    {
        ("Hey! Do you have a minute?", "Hey! Hast du kurz Zeit?"),
        ("Thanks again for yesterday :)", "Danke nochmal für gestern :)"),
        ("Are you coming to the RP event later?", "Kommst du später zum RP-Event?"),
        ("Sure, I'll be right there!", "Klar, bin gleich da!"),
    };

    private static readonly (string En, string De)[] EmoteLines =
    {
        ("laughs quietly.", "lacht leise."),
        ("waves at everyone.", "winkt allen zu."),
        ("stretches and yawns.", "streckt sich und gähnt."),
    };

    private readonly Plugin plugin;
    private readonly Random random = new();
    private readonly Queue<(long DueTick, TestMessageKind Kind)> queue = new();
    private long nextAutoTick;

    public TestMessageService(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public bool AutoMode { get; private set; }

    public bool ConversationRunning => queue.Count > 0;

    public void SetAutoMode(bool enabled)
    {
        AutoMode = enabled;
        nextAutoTick = Environment.TickCount64 + 800;
    }

    public void PlayConversation()
    {
        var now = Environment.TickCount64;
        var script = new[]
        {
            TestMessageKind.Say, TestMessageKind.FreeCompany, TestMessageKind.OwnSay, TestMessageKind.WhisperIncoming,
            TestMessageKind.Emote, TestMessageKind.Party, TestMessageKind.WhisperOutgoing, TestMessageKind.Mention,
            TestMessageKind.Linkshell, TestMessageKind.WhisperIncoming,
        };
        var delay = 0L;
        foreach (var kind in script)
        {
            delay += 900 + random.Next(900);
            queue.Enqueue((now + delay, kind));
        }
    }

    public void Tick()
    {
        var now = Environment.TickCount64;
        while (queue.Count > 0 && queue.Peek().DueTick <= now)
        {
            Send(queue.Dequeue().Kind);
        }

        if (AutoMode && now >= nextAutoTick)
        {
            var kinds = Enum.GetValues<TestMessageKind>();
            Send(kinds[random.Next(kinds.Length)]);
            nextAutoTick = now + 2500 + random.Next(3500);
        }
    }

    public void Send(TestMessageKind kind)
    {
        var german = Loc.Culture.TwoLetterISOLanguageName == "de";
        string Pick((string En, string De)[] lines)
        {
            var line = lines[random.Next(lines.Length)];
            return german ? line.De : line.En;
        }

        var own = plugin.OwnCharacterName;
        var name = Names[random.Next(Names.Length)];
        var entry = new ChatLogEntry
        {
            Sender = name,
            SenderWorld = TestWorld,
            Timestamp = DateTime.Now,
            ContentIdKnown = true,
            ContentId = 0,
        };

        switch (kind)
        {
            case TestMessageKind.WhisperIncoming:
                entry.ChatType = XivChatType.TellIncoming;
                entry.Text = Pick(WhisperLines);
                break;
            case TestMessageKind.WhisperOutgoing:
                entry.ChatType = XivChatType.TellOutgoing;
                entry.Text = Pick(WhisperLines);
                break;
            case TestMessageKind.Say:
                entry.ChatType = XivChatType.Say;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.OwnSay:
                entry.ChatType = XivChatType.Say;
                entry.Sender = string.IsNullOrEmpty(own) ? Loc.T("Test.You") : own;
                entry.SenderWorld = null;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.Party:
                entry.ChatType = XivChatType.Party;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.FreeCompany:
                entry.ChatType = XivChatType.FreeCompany;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.Linkshell:
                entry.ChatType = XivChatType.Ls1;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.CrossWorldLinkshell:
                entry.ChatType = XivChatType.CrossLinkShell1;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.Emote:
                entry.ChatType = XivChatType.CustomEmote;
                entry.Text = Pick(EmoteLines);
                break;
            case TestMessageKind.Yell:
                entry.ChatType = XivChatType.Yell;
                entry.Text = Pick(ChatLines);
                break;
            case TestMessageKind.Mention:
                entry.ChatType = XivChatType.Say;
                var mentionName = MentionName(own);
                entry.Text = german
                    ? $"{mentionName}, kommst du heute Abend auch zum RP?"
                    : $"{mentionName}, are you joining the RP tonight?";
                break;
        }

        plugin.ChatLog.AddTestEntry(entry);
    }

    public int Clear()
    {
        queue.Clear();
        AutoMode = false;
        var removed = plugin.ChatLog.RemoveTestEntries();
        var state = plugin.GetCharacterState();
        foreach (var target in state.RecentWhisperTargets.ToArray())
        {
            if (target.EndsWith("@" + TestWorld, StringComparison.OrdinalIgnoreCase)
                && Names.Any(n => target.StartsWith(n + "@", StringComparison.OrdinalIgnoreCase)))
            {
                plugin.ChatWindowInstance.CloseWhisperTab(plugin.Configuration, state, target);
            }
        }

        plugin.InvalidateChatLayout();
        plugin.SaveConfiguration();
        return removed;
    }

    private string MentionName(string own)
    {
        if (!string.IsNullOrEmpty(own))
        {
            return own.Split(' ')[0];
        }

        return plugin.Configuration.MentionKeywords.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k)) ?? Loc.T("Test.You");
    }
}
