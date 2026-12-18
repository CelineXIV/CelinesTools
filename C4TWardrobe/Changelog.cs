using C4TWardrobe.Windows;

namespace C4TWardrobe;

internal static class Changelog
{
    public static readonly ChangelogEntry[] Entries =
    {
        new("1.2.0.5", "2026-12-19", "",
            Cl.Heading("New: \"Always active\" rules", "Neu: Regeln „Immer aktiv“", "Star"),
            Cl.Text("Under \"When\" you can now choose between \"Always active\" and \"On trigger\". Always-active rules work like a waterfall: of all rules that currently match, the one with the highest priority is worn. If it stops matching, for example because you switch it off, change job or leave the area, the next one takes over right away.\nA rule without conditions becomes your default and is worn whenever nothing else matches. \"On trigger\" keeps the previous behaviour.",
                "Unter „Wann“ kannst du jetzt zwischen „Immer aktiv“ und „Bei Auslöser“ wählen. Immer-aktive Regeln funktionieren wie ein Wasserfall: Von allen Regeln, die gerade passen, wird die mit der höchsten Priorität angezogen. Passt sie nicht mehr, etwa weil du sie ausschaltest, den Job wechselst oder das Gebiet verlässt, übernimmt sofort die nächste.\nEine Regel ohne Bedingungen wird zu deinem Standard und greift immer dann, wenn sonst nichts passt. „Bei Auslöser“ funktioniert wie bisher."),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("The changelog now opens automatically after an update again.", "Das Changelog öffnet sich nach einem Update wieder automatisch.")),
        new("1.2.0.4", "2026-12-19", "",
            Cl.Heading("New: priority for automation", "Neu: Priorität in der Automatik", "Star"),
            Cl.Text("Every rule now has a priority number. If several rules match at the same time, the one with the higher number wins. Rules with the same number turn yellow, and a green crown shows which rule is active right now.\nAlso new: if you put on an outfit yourself, zone, time and weather rules leave it alone until your next job change or login.",
                "Jede Regel hat jetzt eine Prioritätszahl. Passen mehrere Regeln gleichzeitig, gewinnt die mit der höheren Zahl. Regeln mit gleicher Zahl werden gelb markiert, und eine grüne Krone zeigt, welche Regel gerade greift.\nAußerdem neu: Ziehst du selbst ein Outfit an, lassen Gebiets-, Zeit- und Wetter-Regeln es in Ruhe, bis du den Job wechselst oder dich neu einloggst."),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("After a plugin restart, the mods of your last outfit weren't put back on.", "Nach einem Plugin-Neustart wurden die Mods deines letzten Outfits nicht wieder angelegt.")),
        new("1.2.0.3", "2026-12-18", "",
            Cl.Heading("New design", "Neues Design", "Wrench"),
            Cl.Text("I've reworked a lot of the visuals. The menu bar at the top and the switches (e.g. Outfits / Clothing pieces, Appearance / Look parts) now have icons and a smoothly sliding highlight.",
                "Ich habe einiges an der Optik überarbeitet. Die Menüleiste oben und die Umschalter (z. B. Outfits / Kleidungsstücke, Aussehen / Look-Teile) haben jetzt Icons und eine weich gleitende Markierung."),
            Cl.Heading("Automation reworked", "Automatik überarbeitet", "Magic"),
            Cl.Text("Automation has been completely reworked and is now much clearer:",
                "Die Automatik wurde komplett überarbeitet und ist jetzt deutlich übersichtlicher:"),
            Cl.Bullet("When & area: all triggers and areas are now buttons with icons. A green dot shows where you are right now.",
                "Wann & Gebiet: Alle Auslöser und Gebiete sind jetzt Buttons mit Icons. Ein grüner Punkt zeigt, wo du gerade bist."),
            Cl.Bullet("Time of day: simply pick Any time, Day, Night or a custom time. The current Eorzea time is shown with a sun or moon, and you can see at a glance whether the rule is active.",
                "Tageszeit: Wähle einfach Immer, Tag, Nacht oder eine eigene Zeit. Die aktuelle Eorzea-Zeit wird mit Sonne oder Mond angezeigt, und du siehst sofort, ob die Regel gerade aktiv ist."),
            Cl.Bullet("Jobs: \"Specific jobs\" opens a bar with all job icons to click.",
                "Jobs: Mit „Bestimmte Jobs“ öffnet sich eine Leiste mit allen Job-Icons zum Anklicken."),
            Cl.Bullet("Outfits: the list now only shows your C4T Wardrobe outfits. You can still show all Glamourer designs.",
                "Outfits: Die Liste zeigt jetzt nur deine C4T-Wardrobe-Outfits. Alle Glamourer-Designs lassen sich weiterhin einblenden."),
            Cl.Image("automatik-rework.png", "This is what a rule looks like now", "So sieht eine Regel jetzt aus"),
            Cl.Heading("New: weapons in automation", "Neu: Waffen in der Automatik", "Star"),
            Cl.Text("Rules can now put on a weapon too, even mod weapons! Wear the weapon you want and click \"Take worn weapon\". Wardrobe remembers the weapon, dye and mods for your current job. For another job, just switch and press it again.\nWith \"Search\" you can find weapons by name, or see every weapon mod for a job right away, e.g. freehand mods. One click picks the mod together with the weapon it needs.\nWeapon mods are only active on their job. White Mage/Black Mage and Summoner/Scholar can borrow each other's weapons.",
                "Regeln können jetzt auch eine Waffe anlegen, auch Mod-Waffen! Zieh die Waffe an, die du willst, und klicke „Getragene übernehmen“. Wardrobe merkt sich Waffe, Farbe und Mods für deinen aktuellen Job. Für einen weiteren Job einfach wechseln und nochmal drücken.\nÜber „Suchen“ findest du Waffen per Name oder siehst direkt alle Waffen-Mods für einen Job, z. B. Freehand-Mods. Ein Klick wählt Mod und passende Waffe zusammen aus.\nWaffen-Mods sind nur bei ihrem Job aktiv. Weißmagier/Schwarzmagier und Beschwörer/Gelehrter können sich gegenseitig ihre Waffen leihen."),
            Cl.Heading("Fixes", "Fixes", "Wrench"),
            Cl.Bullet("The delete button on rules stuck out past the edge.", "Bei Regeln ragte der Löschknopf über den Rand.")),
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
