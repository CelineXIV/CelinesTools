using C4TChat.Windows;

namespace C4TChat;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.1", "2026-12-18", Loc.Culture.TwoLetterISOLanguageName == "de" ? "Versions-Reset" : "Version reset",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("All C4T plugins now share one version number and start fresh at 1.2.0.1. Why? From now on I'm actively keeping the changelogs up to date in-game, and I wanted a clean start for that.\nAlso, I'm still pretty early on - so feel free to think of the plugins as a beta.",
                "Alle C4T-Plugins haben jetzt eine gemeinsame Versionsnummer und starten mit 1.2.0.1 neu. Warum? Ab sofort pflege ich die Changelogs aktiv im Spiel, und dafür wollte ich einen sauberen Neuanfang.\nAußerdem stehe ich noch recht am Anfang - seht die Plugins also gern noch als Beta an."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart"),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("Torn-off tabs now have the same settings as the main chat.", "Abgelöste Tabs haben jetzt dieselben Einstellungen wie der Hauptchat."),
            Cl.Bullet("Mentions by NPCs no longer trigger a sound effect.", "Erwähnungen von NPCs lösen keinen Soundeffekt mehr aus."),
            Cl.Heading("New: Search", "Neu: Suchfunktion", "Star"),
            Cl.Text("Some of you have probably noticed that the messenger mode and the search take their look from messengers like Discord and co.\nYou can now open the search with Ctrl + F, or with the magnifying glass below the tabs, whenever you're looking for a specific message.",
                "Dem einen oder anderen ist sicher aufgefallen, dass ich mich mit dem Messenger-Modus und der Suche optisch an Messengern wie Discord und Co. orientiert habe.\nMit Strg + F oder alternativ über die Lupe unter den Tabs könnt ihr jetzt die Suche benutzen, falls ihr mal eine bestimmte Nachricht sucht.")),
    };
}
