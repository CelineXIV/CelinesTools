using C4TChat.Windows;

namespace C4TChat;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.5", "2026-12-19", "",
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("The changelog now opens automatically after an update again.", "Das Changelog öffnet sich nach einem Update wieder automatisch.")),
        new("1.2.0.2", "2026-12-18", Loc.Culture.TwoLetterISOLanguageName == "de" ? "Versions-Reset" : "Version reset",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("From now on I'm actively keeping the changelogs up to date in-game. To keep things tidy, all C4T plugins now share one version number and the old entries have been removed.\nI'm still pretty early on - so feel free to think of the plugins as a beta.\n\nA quick heads-up: the plugins' repo address may change at the start of the year. More details will follow.",
                "Ab sofort pflege ich die Changelogs aktiv im Spiel. Damit das übersichtlich bleibt, haben alle C4T-Plugins jetzt eine gemeinsame Versionsnummer, und die alten Einträge wurden entfernt.\nIch stehe noch recht am Anfang - seht die Plugins also gern noch als Beta an.\n\nKleine Info vorab: Anfang des Jahres kann sich die Repo-Adresse der Plugins ändern. Genauere Infos dazu folgen noch."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart"),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("Torn-off tabs now have the same settings as the main chat.", "Abgelöste Tabs haben jetzt dieselben Einstellungen wie der Hauptchat."),
            Cl.Bullet("Mentions by NPCs no longer trigger a sound effect.", "Erwähnungen von NPCs lösen keinen Soundeffekt mehr aus."),
            Cl.Heading("New: Search", "Neu: Suchfunktion", "Star"),
            Cl.Text("Some of you have probably noticed that the messenger mode and the search take their look from messengers like Discord and co.\nYou can now open the search with Ctrl + F, or with the magnifying glass below the tabs, whenever you're looking for a specific message.",
                "Dem einen oder anderen ist sicher aufgefallen, dass ich mich mit dem Messenger-Modus und der Suche optisch an Messengern wie Discord und Co. orientiert habe.\nMit Strg + F oder alternativ über die Lupe unter den Tabs könnt ihr jetzt die Suche benutzen, falls ihr mal eine bestimmte Nachricht sucht.")),
    };
}
