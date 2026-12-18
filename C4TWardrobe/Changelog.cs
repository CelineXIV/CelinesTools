using C4TWardrobe.Windows;

namespace C4TWardrobe;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.2", "2026-12-18", "",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("From now on I'm actively keeping the changelogs up to date in-game. To keep things tidy, all C4T plugins now share one version number and the old entries have been removed.\nI'm still pretty early on - so feel free to think of the plugins as a beta.\n\nA quick heads-up: the plugins' repo address may change at the start of the year. More details will follow.",
                "Ab sofort pflege ich die Changelogs aktiv im Spiel. Damit das übersichtlich bleibt, haben alle C4T-Plugins jetzt eine gemeinsame Versionsnummer, und die alten Einträge wurden entfernt.\nIch stehe noch recht am Anfang - seht die Plugins also gern noch als Beta an.\n\nKleine Info vorab: Anfang des Jahres kann sich die Repo-Adresse der Plugins ändern. Genauere Infos dazu folgen noch."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart"),
            Cl.Heading("Features & info", "Features & Info", "Star"),
            Cl.Text("For most of you this plugin will still be completely new. Like all my plugins, it was originally made for my own use.\nIn this case, mod conflicts annoyed me to no end, so I built a system that makes it easier to set up multiple clothing pieces, character designs and emotes.\n\nFor character designs and clothing, it creates matching designs in Glamourer, including the right mod associations.",
                "Für die meisten wird dieses Plugin noch völlig unbekannt sein. Wie alle meine Plugins ist es eigentlich für den eigenen Gebrauch entstanden.\nIn diesem Fall haben mich Mod-Konflikte ungemein genervt, weshalb ich mir ein System gebaut habe, mit dem sich mehrere Kleidungsstücke, Charakter-Designs und Emotes einfacher einstellen lassen.\n\nDabei werden für Charakter-Designs und Kleidung passende Designs in Glamourer erstellt, inklusive der passenden Mod-Verknüpfungen (Mod Associations).")),
    };
}
