using KitC4T.Windows;

namespace KitC4T;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.1.0", "2026-12-20", "",
            Cl.Heading("New", "Neu", "Star"),
            Cl.Bullet("Shopping list: Teamcraft import links are supported.",
                "Einkaufsliste: Teamcraft-Importlinks werden unterstützt."),
            Cl.Bullet("Shopping list: realistic totals - market tax is included and large quantities are spread across several listings (breakdown on hover).",
                "Einkaufsliste: Realistische Summen - Marktsteuer wird eingerechnet und große Mengen werden auf mehrere Angebote verteilt (Aufteilung beim Drüberfahren)."),
            Cl.Bullet("Housing Tracker: watchlist (star) - separate from your lottery tickets.",
                "Housing Tracker: Merkliste (Stern) - getrennt von deinen Losen."),
            Cl.Bullet("Housing Tracker: your tickets and watched plots show the current number of tickets and your chance.",
                "Housing Tracker: Deine Lose und gemerkte Grundstücke zeigen aktuelle Lose und deine Chance."),
            Cl.Heading("Improved", "Verbessert", "Magic"),
            Cl.Bullet("Shopping list completely redesigned.",
                "Einkaufsliste komplett neu gestaltet."),
            Cl.Bullet("Housing Tracker completely redesigned: compact header with countdown, tidier filters, smaller cards, settings behind the cog.",
                "Housing Tracker komplett neu gestaltet: kompakte Kopfzeile mit Countdown, aufgeräumte Filter, kleinere Kacheln, Einstellungen im Zahnrad."),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("Shopping list: prices no longer add up when a list is imported several times - only one list is loaded at a time.",
                "Einkaufsliste: Preise addieren sich nicht mehr, wenn eine Liste mehrfach importiert wird - es ist immer nur eine Liste geladen.")),
        new("1.2.0.5", "2026-12-19", "",
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("The changelog now opens automatically after an update again.", "Das Changelog öffnet sich nach einem Update wieder automatisch.")),
        new("1.2.0.2", "2026-12-18", "",
            Cl.Heading("Attention", "Achtung", "ExclamationTriangle"),
            Cl.Text("From now on I'm actively keeping the changelogs up to date in-game. To keep things tidy, all C4T plugins now share one version number and the old entries have been removed.\nI'm still pretty early on - so feel free to think of the plugins as a beta.\n\nA quick heads-up: the plugins' repo address may change at the start of the year. More details will follow.",
                "Ab sofort pflege ich die Changelogs aktiv im Spiel. Damit das übersichtlich bleibt, haben alle C4T-Plugins jetzt eine gemeinsame Versionsnummer, und die alten Einträge wurden entfernt.\nIch stehe noch recht am Anfang - seht die Plugins also gern noch als Beta an.\n\nKleine Info vorab: Anfang des Jahres kann sich die Repo-Adresse der Plugins ändern. Genauere Infos dazu folgen noch."),
            Cl.Heading("Thank you all for testing!!!", "Danke an euch fürs Testen!!!", "Heart")),
    };
}
