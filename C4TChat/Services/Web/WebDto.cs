using System.Collections.Generic;

namespace C4TChat.Services.Web;

internal sealed class WebTextSegmentDto
{
    public string Text { get; set; } = string.Empty;

    public string ColorCss { get; set; } = string.Empty;

    public int? LinkIndex { get; set; }
}

internal sealed class WebMessageDto
{
    public long Sequence { get; set; }

    public string Sender { get; set; } = string.Empty;

    public string SenderColorCss { get; set; } = string.Empty;

    public string ChannelTag { get; set; } = string.Empty;

    public string ChannelColorCss { get; set; } = string.Empty;

    public List<WebTextSegmentDto> Segments { get; set; } = new();

    public string Time { get; set; } = string.Empty;

    public string? Note { get; set; }

    public bool Bookmarked { get; set; }

    public string? RelationIcon { get; set; }

    public bool CanReply { get; set; }

    public bool IsWhisper { get; set; }

    public string? WhisperTarget { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    public string? AvatarKey { get; set; }

    public string? AvatarVersion { get; set; }

    public string? AvatarCrop { get; set; }

    public long TimestampMs { get; set; }

    public bool Mention { get; set; }

    public bool Own { get; set; }
}

internal sealed class WebBookmarkRequest
{
    public long Sequence { get; set; }
}

internal sealed class WebReplyRequest
{
    public long Sequence { get; set; }
}

internal sealed class WebOlderHistoryRequest
{
    public int Skip { get; set; }

    public int Count { get; set; } = 50;
}

internal sealed class WebBookmarkRemoveRequest
{
    public string Key { get; set; } = string.Empty;
}

internal sealed class WebBookmarkDto
{
    public string Key { get; set; } = string.Empty;

    public string Time { get; set; } = string.Empty;

    public string ChannelTag { get; set; } = string.Empty;

    public string ChannelColorCss { get; set; } = string.Empty;

    public string Sender { get; set; } = string.Empty;

    public string Text { get; set; } = string.Empty;
}

internal sealed class WebTabDto
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Notify { get; set; } = "all";
}

internal sealed class WebWhisperDto
{
    public string Target { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string? AvatarKey { get; set; }
}

internal sealed class WebViewDto
{
    public List<WebTabDto> Tabs { get; set; } = new();

    public List<WebWhisperDto> Whispers { get; set; } = new();

    public string? ActiveTabId { get; set; }

    public string ActiveWhisperTarget { get; set; } = string.Empty;

    public string Channel { get; set; } = string.Empty;

    public int LinkshellNumber { get; set; }

    public int CrossWorldLinkshellNumber { get; set; }

    public bool Messenger { get; set; }

    public bool ShowTimestamps { get; set; } = true;

    public bool DateSeparators { get; set; }

    public bool NewMessagesDivider { get; set; }

    public bool CollapseRepeats { get; set; }

    public bool GroupMessages { get; set; }

    public string Design { get; set; } = "standard";

    public string Lang { get; set; } = "en";

    public string ChannelTag { get; set; } = string.Empty;

    public string ChannelLabel { get; set; } = string.Empty;

    public string ChannelColorCss { get; set; } = string.Empty;

    public string Placeholder { get; set; } = string.Empty;
}

internal sealed class WebChannelDto
{
    public string Id { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public string Tag { get; set; } = string.Empty;

    public string ColorCss { get; set; } = string.Empty;
}

internal sealed class WebNumberedChannelDto
{
    public int Number { get; set; }

    public string Name { get; set; } = string.Empty;

    public string ColorCss { get; set; } = string.Empty;
}

internal sealed class WebChannelOptionsDto
{
    public List<WebNumberedChannelDto> Linkshells { get; set; } = new();

    public List<WebNumberedChannelDto> CrossWorldLinkshells { get; set; } = new();

    public List<string> PartyMembers { get; set; } = new();

    public List<WebChannelDto> Channels { get; set; } = new();
}

internal sealed class WebAuthRequest
{
    public string Code { get; set; } = string.Empty;
}

internal sealed class WebSendRequest
{
    public string Text { get; set; } = string.Empty;
}

internal sealed class WebTabSwitchRequest
{
    public string TabId { get; set; } = string.Empty;
}

internal sealed class WebWhisperSwitchRequest
{
    public string Target { get; set; } = string.Empty;
}

internal sealed class WebChannelSwitchRequest
{
    public string Channel { get; set; } = string.Empty;

    public int? Number { get; set; }
}

internal sealed class WebLinkClickRequest
{
    public long Sequence { get; set; }

    public int LinkIndex { get; set; }
}

internal sealed class WebErrorResponse
{
    public string Error { get; set; } = string.Empty;

    public WebErrorResponse()
    {
    }

    public WebErrorResponse(string error)
    {
        Error = error;
    }
}
