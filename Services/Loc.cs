// Interface language: French when Windows is in French, English otherwise.
// English text is the key; T() returns the French one when there is one.
// Apply() translates a window's XAML texts once, after InitializeComponent.

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace NothingBuds.Services;

public static class Loc
{
    // NOTHINGBUDS_LANG=en or fr overrides Windows' language (handy for screenshots).
    public static readonly bool French =
        (Environment.GetEnvironmentVariable("NOTHINGBUDS_LANG") ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName)
            .StartsWith("fr", StringComparison.OrdinalIgnoreCase);

    public static string T(string en)
    {
        if (!French || string.IsNullOrEmpty(en)) return en;
        if (Fr.TryGetValue(en, out var fr)) return fr;
        // Texts built around a value: "Connected (2)", "Connect failed: …"
        foreach (var (prefix, frPrefix) in Prefixes)
            if (en.StartsWith(prefix, StringComparison.Ordinal)) return frPrefix + en[prefix.Length..];
        return en;
    }

    /// <summary>Translates every text of a window or control tree (also the collapsed tabs).</summary>
    public static void Apply(DependencyObject root)
    {
        if (!French) return;
        Walk(root);
    }

    private static void Walk(DependencyObject o)
    {
        switch (o)
        {
            case TextBlock tb:
                // Snapshot first: changing a Run's text can rebuild the inline list.
                var runs = tb.Inlines.OfType<Run>().ToList();
                if (runs.Count == 1 && tb.Inlines.Count == 1) tb.Text = T(tb.Text);
                else foreach (var run in runs) run.Text = T(run.Text);
                break;
            case HeaderedContentControl h when h.Header is string hs:
                h.Header = T(hs);
                break;
        }
        if (o is ContentControl cc && cc.Content is string cs) cc.Content = T(cs);
        if (o is FrameworkElement fe && fe.ToolTip is string tip) fe.ToolTip = T(tip);
        foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().ToList())
            Walk(child);
    }

    private static readonly (string, string)[] Prefixes =
    {
        ("Connected (", "Connecté ("),
        ("Connect failed: ", "Échec de la connexion : "),
        ("Firmware: ", "Firmware : "),
        ("Also connected: ", "Aussi connecté : "),
    };

    private static readonly Dictionary<string, string> Fr = new()
    {
        // tabs and section titles
        ["Home"] = "Accueil", ["Sound"] = "Son", ["Find"] = "Trouver", ["Auto"] = "Auto", ["Settings"] = "Réglages",
        ["ACTIVE DEVICE"] = "APPAREIL ACTIF", ["APP PROFILES"] = "PROFILS PAR APPLI", ["AUTOMATIONS"] = "AUTOMATISMES",
        ["DEVICES"] = "APPAREILS", ["DUAL CONNECTION"] = "DOUBLE CONNEXION", ["EQUALISER"] = "ÉGALISEUR",
        ["FIND MY BUDS"] = "RETROUVER MES ÉCOUTEURS", ["LISTENING"] = "ÉCOUTE", ["NOISE CONTROL"] = "CONTRÔLE DU BRUIT",
        ["SETTINGS"] = "RÉGLAGES", ["VOLUME"] = "VOLUME",
        // small labels
        ["LEFT"] = "GAUCHE", ["RIGHT"] = "DROITE", ["CASE"] = "BOÎTIER", ["BUDS"] = "ÉCOUTEURS", ["APP"] = "APPLI",
        ["NOISE"] = "BRUIT", ["LOW LAG"] = "LATENCE", ["BASS"] = "GRAVES", ["MID"] = "MÉDIUMS", ["TREBLE"] = "AIGUS",
        // noise control
        ["Noise cancelling"] = "Réduction de bruit", ["Transparency"] = "Transparence", ["Off"] = "Désactivé",
        ["Adaptive"] = "Adaptatif", ["Low"] = "Faible", ["Mid"] = "Moyen", ["High"] = "Élevé", ["On"] = "Activé",
        ["Transp."] = "Transp.",
        // home
        ["No device"] = "Aucun appareil", ["My devices"] = "Mes appareils", ["Connected"] = "Connecté",
        ["Disconnected"] = "Déconnecté", ["Not connected"] = "Non connecté",
        ["Disconnected, retrying…"] = "Déconnecté, nouvel essai…",
        ["Case  ·  place a bud inside to read it"] = "Boîtier  ·  mets un écouteur dedans",
        ["Shared with phone"] = "Partagé avec le téléphone",
        ["Previous"] = "Précédent", ["Next"] = "Suivant", ["Play / pause"] = "Lecture / pause",
        ["Click to jump"] = "Clique pour aller à ce moment", ["Refresh (F5)"] = "Actualiser (F5)",
        ["Open NothingBuds"] = "Ouvrir NothingBuds", ["Unknown track"] = "Titre inconnu",
        // sound
        ["Low lag mode"] = "Mode faible latence", ["In-ear detection"] = "Détection dans l'oreille",
        ["Pauses the music when you take an earbud out"] = "Met la musique en pause quand tu retires un écouteur",
        ["Personalized ANC"] = "ANC personnalisée",
        ["Dirac OPTEO"] = "Dirac OPTEO", ["Rock"] = "Rock", ["Vocals"] = "Voix", ["Pop"] = "Pop",
        ["Electronic"] = "Électro", ["Classical"] = "Classique", ["Custom"] = "Perso",
        ["Balanced"] = "Équilibré", ["Voice"] = "Voix", ["Treble"] = "Aigus", ["Bass"] = "Graves",
        // find
        ["Ring left"] = "Faire sonner G", ["Ring right"] = "Faire sonner D", ["Stop left"] = "Arrêter G",
        ["Stop right"] = "Arrêter D", ["Stop"] = "Stop", ["Start radar"] = "Lancer le radar", ["Stop radar"] = "Arrêter le radar",
        ["Lost a bud? Start the radar and walk around slowly: more dots, closer. Once close, make it ring. The buds must be out of the case."] =
            "Un écouteur perdu ? Lance le radar et marche doucement : plus de points, plus près. Une fois proche, fais-le sonner. Les écouteurs doivent être hors du boîtier.",
        ["WARMER"] = "PLUS CHAUD", ["COLDER"] = "PLUS FROID",
        ["OFF"] = "ARRÊTÉ", ["NO DEVICE"] = "AUCUN APPAREIL", ["BLUETOOTH LE UNAVAILABLE"] = "BLUETOOTH LE INDISPONIBLE",
        ["SEARCHING…"] = "RECHERCHE…", ["LOST SIGNAL"] = "SIGNAL PERDU",
        ["Right here"] = "Juste là", ["Very close"] = "Tout près", ["Close"] = "Proche",
        ["Getting warm"] = "Tu chauffes", ["Far away"] = "Loin",
        // auto
        ["Vocals EQ during calls"] = "EQ Voix pendant les appels",
        ["Switches when any app uses a microphone"] = "Dès qu'une appli utilise le micro",
        ["Transparency during calls"] = "Transparence pendant les appels",
        ["Hear your own voice, back to your mode after"] = "Pour entendre ta voix, puis retour à ton mode",
        ["Low lag for games"] = "Faible latence pour les jeux",
        ["While a fullscreen game is in front"] = "Quand un jeu en plein écran est devant",
        ["Sound follows the buds"] = "Le son suit les écouteurs",
        ["Windows switches its output to the buds when they connect"] = "Windows passe sur les écouteurs dès qu'ils se connectent",
        ["While one of these apps is in front, the buds switch to its settings, then back."] =
            "Quand une de ces applis est devant, les écouteurs prennent ses réglages, puis reviennent.",
        ["No profiles yet."] = "Aucun profil pour l'instant.", ["Save profile"] = "Enregistrer le profil",
        ["Remove"] = "Supprimer", ["Don't change"] = "Ne pas changer",
        ["Low lag"] = "Faible latence", ["Normal lag"] = "Latence normale",
        // settings
        ["Add device"] = "Ajouter", ["Click a name to rename it"] = "Clique sur un nom pour le renommer", ["Forget"] = "Oublier", ["Colour"] = "Couleur",
        ["Two devices at once"] = "Deux appareils à la fois",
        ["This PC and your phone, the buds follow what plays"] = "Ce PC et ton téléphone, les écouteurs suivent ce qui joue",
        ["Off: the buds stay with one device at a time."] = "Désactivé : les écouteurs restent sur un seul appareil.",
        ["Looking for the devices these buds know…"] = "Recherche des appareils connus des écouteurs…",
        ["Connect"] = "Connecter", ["Disconnect"] = "Déconnecter", ["This PC"] = "Ce PC",
        ["Update available"] = "Mise à jour disponible", ["A newer version is on GitHub"] = "Une version plus récente est sur GitHub",
        ["Download"] = "Télécharger", ["Start with Windows"] = "Lancer avec Windows",
        ["Share with phone"] = "Partager avec le téléphone",
        ["Frees the buds 30 s after you close this window"] = "Libère les écouteurs 30 s après la fermeture de la fenêtre",
        ["Notify when fully charged"] = "Prévenir quand la charge est complète",
        ["Pop-ups"] = "Pop-ups", ["Mode changes, buds connecting, low battery"] = "Changement de mode, connexion, batterie faible",
        ["Hand over to phone now"] = "Rendre au téléphone maintenant",
        ["Scanning paired Bluetooth devices…"] = "Recherche des appareils Bluetooth appairés…",
        ["Only one app can control the buds at a time: close Nothing X on your phone (or turn its Bluetooth off), open the case, then scan again."] =
            "Une seule appli peut piloter les écouteurs à la fois : ferme Nothing X sur ton téléphone (ou coupe son Bluetooth), ouvre le boîtier, puis relance.",
        ["No Nothing/CMF buds found. Pair them in Windows Bluetooth settings first (case open, setup button 2s), then scan again."] =
            "Aucun écouteur Nothing/CMF trouvé. Appaire-les d'abord dans les réglages Bluetooth de Windows (boîtier ouvert, bouton 2 s), puis relance.",
        ["Connect failed."] = "Échec de la connexion.",
        // device manager states
        ["Idle"] = "En attente", ["Reconnecting…"] = "Reconnexion…", ["Connecting…"] = "Connexion…", ["Syncing…"] = "Synchronisation…",
        ["No remembered devices. Use Add device"] = "Aucun appareil enregistré. Utilise Ajouter",
        ["No remembered devices reachable, retrying…"] = "Aucun appareil joignable, nouvel essai…",
        ["Shared with your phone. Open this window to take control back"] = "Partagé avec ton téléphone. Ouvre cette fenêtre pour reprendre la main",
        // tray, notifications, pop-ups
        ["Open"] = "Ouvrir", ["Refresh"] = "Actualiser", ["Hand over to phone"] = "Rendre au téléphone",
        ["Take buds back"] = "Reprendre les écouteurs", ["Quit"] = "Quitter",
        ["A newer NothingBuds is on GitHub. Open Settings to download it."] =
            "Une version plus récente de NothingBuds est sur GitHub. Ouvre les Réglages pour la télécharger.",
        ["Low battery"] = "Batterie faible", ["Fully charged"] = "Charge complète",
        ["Left earbud"] = "Écouteur gauche", ["Right earbud"] = "Écouteur droit", ["Earbuds"] = "Écouteurs", ["Case"] = "Boîtier",
        ["TRANSPARENCY"] = "TRANSPARENCE", ["NOISE CONTROL OFF"] = "BRUIT : DÉSACTIVÉ", ["CONNECTED"] = "CONNECTÉ",
        ["low battery"] = "batterie faible", ["charging"] = "en charge",
    };
}
