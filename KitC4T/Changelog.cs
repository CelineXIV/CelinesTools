using KitC4T.Windows;

namespace KitC4T;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.1", "2026-12-18", "",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("All C4T plugins now share one version number and start fresh at 1.2.0.1. Why? From now on I'm actively keeping the changelogs up to date in-game, and I wanted a clean start for that.\nAlso, I'm still pretty early on - so feel free to think of the plugins as a beta.",
                "Alle C4T-Plugins haben jetzt eine gemeinsame Versionsnummer und starten mit 1.2.0.1 neu. Warum? Ab sofort pflege ich die Changelogs aktiv im Spiel, und dafür wollte ich einen sauberen Neuanfang.\nAußerdem stehe ich noch recht am Anfang - seht die Plugins also gern noch als Beta an."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart")),
    };
}
