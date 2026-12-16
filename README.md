# NothingBuds for Windows petit fork

Fork de [romangobb/nothing-buds-windows](https://github.com/romangobb/nothing-buds-windows).

J'ai modifié l'appli parce qu'elle ne fonctionnait pas avec mes écouteurs (CMF Buds Pro 2) dans sa version d'origine. J'en ai aussi profité pour retoucher le design et ajouter quelques petites fonctionnalités.

Merci au repo de base ❤️ : tout le travail sur le protocole Nothing vient de là. Le README d'origine est dans [README.upstream.md](README.upstream.md).

<p align="center">
  <img src="docs/window.png" width="360" alt="Fenêtre principale">
  &nbsp;
  <img src="docs/panel.png" width="330" alt="Mini-panneau">
  &nbsp;
  <img src="docs/auto.png" width="360" alt="Onglet Auto">
</p>

## Ce qui change

**Pour que ça marche**
- L'appli trouve le bon canal Bluetooth automatiquement (via SDP). Le canal était codé en dur et ce n'était pas le bon sur mes écouteurs.
- La connexion est fiable : délais maximum, plus de connexions fantômes qui bloquaient les écouteurs, plus de connexions en double.
- Le scan ne teste que les appareils qui ressemblent à des écouteurs Nothing ou CMF, au lieu de tous les appareils appairés.
- Une seule instance de l'appli tourne à la fois.

**Partage avec le téléphone**
- Les écouteurs n'acceptent qu'une seule connexion de contrôle à la fois. L'appli la rend au téléphone 30 s après la fermeture de la fenêtre et la reprend quand tu la rouvres.
- Bouton « Hand over to phone » pour la rendre tout de suite.

**Design**
- Thème inspiré de Nothing OS : noir, cartes graphite, chiffres en points (dot-matrix).
- Icône près de l'horloge avec le % de batterie dessiné en points.
- Mini-panneau au clic sur l'icône : batterie, temps restant, modes de réduction de bruit et titre en cours.
- Fenêtre en 5 onglets (Home, Sound, Find, Auto, Settings), Ctrl+1 à 5 pour passer de l'un à l'autre.

**Petites fonctionnalités**
- Batterie lue via Windows même quand c'est le téléphone qui a les écouteurs.
- Modes de réduction de bruit depuis le menu de l'icône.
- Pop-up en points quand les écouteurs se connectent (avec la batterie G / D / boîtier) et en rouge quand la batterie est faible. Notification Windows quand la charge est complète.
- L'appli prévient quand une nouvelle version est disponible sur GitHub (bouton « Télécharger » dans Réglages).
- Estimation du temps restant.
- Interface en français si Windows est en français, en anglais sinon.
- Renommer ses écouteurs dans Réglages › Appareils (le nom s'affiche partout dans l'appli).
- Volume des écouteurs en points dans le mini-panneau (clic, glisser ou molette).
- Clic sur la barre de progression de la musique pour avancer ou reculer (si l'appli qui joue l'accepte).
- Pendant les appels (toutes les applis qui utilisent le micro) : EQ Vocals et Transparence, puis retour aux réglages d'avant.
- Faible latence activée automatiquement pendant les jeux en plein écran.
- Infos de l'appareil, autres appareils connectés aux écouteurs.

**Repris du fork de [Deepanshu0211](https://github.com/Deepanshu0211/nothing-buds-windows)** (merci aussi 🙏)
- Le son de Windows bascule sur les écouteurs dès qu'ils se connectent.
- Profils par appli : réduction de bruit, EQ et latence changent quand une appli passe au premier plan, puis reviennent.
- Titre en cours (Spotify, navigateur…) dans la carte de l'accueil : pochette, progression en points, précédent / lecture / suivant.
- Radar pour retrouver un écouteur perdu, grâce à son signal Bluetooth.
- Petite pop-up en points quand le mode change hors de la fenêtre (tap sur les écouteurs, profil, appel, jeu).
- Double connexion : voir le PC et le téléphone connectés aux écouteurs, en déconnecter un, activer ou couper le multipoint.
- Les écouteurs Nothing/CMF connectés à Windows s'ajoutent tout seuls, sans « Add device ».

Chaque automatisme a son interrupteur dans les réglages.

## Installer

Windows 10 (2004) ou plus récent, avec le [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0).

**Le plus simple** : télécharge le zip de la [dernière release](https://github.com/icare0/nothing-buds-windows/releases/latest), dézippe-le, puis lance dans ce dossier :

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -Autostart
```

**Depuis le code** (il faut le SDK .NET) :

```powershell
git clone https://github.com/icare0/nothing-buds-windows
cd nothing-buds-windows
dotnet publish NothingBuds.csproj -c Release --no-self-contained -o publish
powershell -ExecutionPolicy Bypass -File install.ps1 -Autostart
```

Les écouteurs doivent déjà être appairés à Windows. Si l'appli ne les trouve pas, ferme Nothing X sur ton téléphone : il garde la connexion de contrôle.

Astuce : `NothingBuds.exe --panel` ouvre directement le mini-panneau, par exemple depuis un raccourci clavier PowerToys.

## Licence

MIT, comme le projet d'origine. Projet non officiel, sans lien avec Nothing Technology Limited.
