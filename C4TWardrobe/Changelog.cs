using C4TWardrobe.Windows;

namespace C4TWardrobe;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.1", "2026-12-18", "",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("All C4T plugins now share one version number and start fresh at 1.2.0.1. Why? From now on I'm actively keeping the changelogs up to date in-game, and I wanted a clean start for that.\nAlso, I'm still pretty early on - so feel free to think of the plugins as a beta.",
                "Alle C4T-Plugins haben jetzt eine gemeinsame Versionsnummer und starten mit 1.2.0.1 neu. Warum? Ab sofort pflege ich die Changelogs aktiv im Spiel, und dafür wollte ich einen sauberen Neuanfang.\nAußerdem stehe ich noch recht am Anfang - seht die Plugins also gern noch als Beta an."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart"),
            Cl.Heading("Features & info", "Features & Info", "Star"),
            Cl.Text("For most of you this plugin will still be completely new. Like all my plugins, it was originally made for my own use.\nIn this case, mod conflicts annoyed me to no end, so I built a system that makes it easier to set up multiple clothing pieces, character designs and emotes.\n\nFor character designs and clothing, it creates matching designs in Glamourer, including the right mod associations.",
                "Für die meisten wird dieses Plugin noch völlig unbekannt sein. Wie alle meine Plugins ist es eigentlich für den eigenen Gebrauch entstanden.\nIn diesem Fall haben mich Mod-Konflikte ungemein genervt, weshalb ich mir ein System gebaut habe, mit dem sich mehrere Kleidungsstücke, Charakter-Designs und Emotes einfacher einstellen lassen.\n\nDabei werden für Charakter-Designs und Kleidung passende Designs in Glamourer erstellt, inklusive der passenden Mod-Verknüpfungen (Mod Associations).")),
    };
}
