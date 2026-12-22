# Protocole Caméra Téléphone, version 1

Le téléphone écoute sur TCP **4848**, le PC s'y connecte. Ce sens évite toute règle de
pare-feu sur le PC et marche à l'identique en Wi-Fi, par `adb forward` (Android USB) et
par le service USB d'Apple (iPhone USB).

Message : `u32 longueur` (gros-boutiste, type compris), `u8 type`, contenu.
Maximum 8 Mio vers le PC, 4 Kio vers le téléphone. Au-delà : connexion fermée.

| Type | Sens | Contenu |
|---|---|---|
| 1 HELLO | tél → PC | JSON `{v, id, name, os, nonce}`, envoyé dès la connexion |
| 2 AUTH | PC → tél | JSON `{mac, name}` ; `mac` = hex(HMAC-SHA256(clé = code, message = nonce)) |
| 3 RESULT | tél → PC | JSON `{ok, error}` ; `error` : `code` ou `locked` (5 échecs, 30 s) |
| 4 FRAME | tél → PC | `u8` quarts de tour horaires à appliquer (0 à 3), puis JPEG |
| 5 CONTROL | PC → tél | JSON, champs facultatifs : `facing` (`front`/`back`), `height` (720/1080), `torch` |
| 6 STATE | tél → PC | JSON `{facing, height, torch, hasTorch}`, après RESULT et à chaque changement |
| 7 PING | deux sens | vide ; le PC l'envoie toutes les 2 s, le téléphone répond |

- Sans message pendant 8 s, chaque côté ferme la connexion.
- Une seule liaison active : un nouveau PC authentifié remplace le précédent.
- Réseau lent : le téléphone garde seulement la dernière image, jamais de file d'attente.
- L'image n'est pas chiffrée : à utiliser en USB ou sur un Wi-Fi de confiance.
