# Caméra Téléphone

L'appareil photo d'un iPhone ou d'un Android devient une vraie webcam Windows,
« Camera Telephone », dans Zoom, Teams, Meet, etc. Trois applications natives, sans OBS
ni navigateur.

| Dossier | Contenu |
|---|---|
| `windows/` | Application C#, webcam virtuelle et installateur |
| `android/` | App Android 7 et plus (Kotlin, CameraX) |
| `ios/` | App iOS 16 et plus (Swift) |
| `outils/` | Faux téléphone pour les tests, icônes |

Dialogue entre le téléphone et le PC : [PROTOCOLE.md](PROTOCOLE.md).

## Installer

Dans GitHub, onglet **Actions**, ouvrez la dernière compilation réussie et téléchargez :

- `CameraTelephone-Windows` : l'installateur. Il n'est pas signé : si Windows affiche
  « Windows a protégé votre ordinateur », Informations complémentaires puis Exécuter quand même.
- `CameraTelephone-Android` : l'APK, à ouvrir sur le téléphone. Il est signé avec une clé de
  test qui change à chaque compilation : désinstallez l'ancienne version avant d'en mettre une autre.
- `CameraTelephone-iOS-non-signe` : l'IPA, à signer avec votre compte Apple avant installation.

## Utiliser

1. Ouvrez l'app sur le téléphone et laissez-la à l'écran.
2. Sur le PC, branchez le câble ou cliquez sur **Rechercher** (même Wi-Fi), puis **Connecter**.
3. La première fois, tapez le code à 6 chiffres affiché sur le téléphone.
4. Dans votre appli de visio, choisissez la caméra **Camera Telephone**.

Android par câble : activez le débogage USB. iPhone par câble : installez iTunes ou
« Appareils Apple » depuis le Microsoft Store.

Limites : pas de son ; pas de chiffrement en Wi-Fi, donc réseau de confiance seulement ;
l'application Windows doit rester ouverte.
