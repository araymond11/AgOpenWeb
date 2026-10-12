# APK de test GNSS TCP — 10 octobre 2026

## Fichier

L’APK installable est dans :

`Platforms/AgOpenWeb.Android/bin/Debug/net10.0-android/AgOpenWeb-GNSS-TCP-test-2026-10-10.apk`

- Taille : 112 249 383 octets, environ 107 Mio.
- Application : `com.agopenweb.android`, version affichée `26.7.0`, code `1`.
- Android minimum : API 23 (Android 6) ; architectures ARM32, ARM64 et x86-64.
- Build **Debug**, autonome, signé avec une clé de test ; ce n’est pas une release de production.
- SHA-256 : `0d9a480eed36ef9bd249a713624d9b64618e918f4495cfdf1f10000961a0f826`.
- Certificat de test SHA-256 : `66331773747b51f2ea3531dc704520337ac06aee05208eb9311cfebe23422390`.

La clé de test est conservée hors Git dans `.android-signing/debug.keystore`
(fichier en permissions 600, répertoire en permissions 700). Conserver cette clé pour les
futures mises à jour du même APK.
Ne pas distribuer la clé avec l’APK.

## Installation et connexion

1. Copier l’APK sur la tablette et l’ouvrir pour l’installer. Android peut demander
   d’autoriser l’installation depuis l’application utilisée pour ouvrir le fichier.
2. Connecter le ZED-F9P à GNSS Master et y activer les corrections RTK.
3. Activer le serveur TCP de GNSS Master, par exemple sur le port `10110`, et vérifier
   que le récepteur émet **GGA et RMC au même rythme**. Pour le guidage, viser 10 Hz
   si la configuration du récepteur le permet et activer le NMEA haute précision.
4. Dans AgOpenWeb, ouvrir **Network IO → Local receiver TCP**, entrer le même port,
   cocher **Use local TCP GPS**, puis **Apply GPS source**. Le véhicule doit être
   arrêté et l’autoguidage désengagé.
5. Vérifier **Receiving GPS**, le débit reçu et **TCP NMEA**. **RTK Fixed** doit
   correspondre au statut réellement obtenu dans le récepteur.

Les deux applications tournent sur la même tablette : l’adresse est `127.0.0.1`.
La permission Android de localisation n’est pas nécessaire pour cette entrée TCP.
La date et l’heure de la tablette doivent être correctes.

Si une version déjà installée utilise un autre certificat, Android peut refuser sa
mise à jour par cette version de test. Exporter les champs et réglages avant toute
désinstallation : supprimer l’application peut supprimer ses données locales.

## Vérifications réalisées

- Compilation et création du paquet : **0 erreur**, 102 avertissements du compilateur
  et des analyseurs. Les avertissements ne sont pas assimilés à des tests réussis.
- JDK utilisé : **Microsoft OpenJDK 17.0.20.1+1**, téléchargé depuis le lien officiel et
  vérifié contre le SHA-256 publié :
  `a61837df9f18cf8c5bcff5c87b4f69267783d9eeb7d8ecbd05a831a530fb99de`.
  Le JDK 17.0.14 de l’audit initial n’a pas été utilisé pour ce build.
- Signature de l’APK vérifiée par `apksigner` : v1, v2 et v3 valides.
- Archive ZIP contrôlée sans erreur de CRC ; les trois bibliothèques natives
  `libSkiaSharp.so` présentes correspondent exactement au paquet officiel audité.
- **68 tests réussis, 0 échec, 0 ignoré**, en environ quatre secondes, sur le Mac :
  `ExternalLocationMapperTests`, `LocalGnssTcpServiceTests`, `NmeaEpochReaderTests`,
  `GpsFixQualityValidatorTests`, `LocationSourceArbitrationTests`.

Les tests ont été compilés depuis les fichiers du dépôt dans un projet temporaire
isolé : `/private/tmp/agopenweb-gnss-tests/Gnss.Tests.csproj`. Le résultat TRX est dans
`/private/tmp/agopenweb-gnss-tests/results/gnss-tests.trx`, avec une copie conservée
dans [security/gnss-tests-2026-10-10.trx](security/gnss-tests-2026-10-10.trx).

La restauration de la suite générale n’a signalé aucune vulnérabilité NuGet, mais la
vérification indépendante des signatures de deux anciennes dépendances téléchargées
(`Newtonsoft.Json` 13.0.1 et `System.Diagnostics.EventLog` 6.0.0) a échoué sur ce Mac
(certificats expirés/chaîne d’horodatage explicitement rejetée). Aucune option de
confiance n’a été désactivée pour les accepter. Le projet GPS isolé ne dépend d’aucun
de ces deux paquets et utilise Newtonsoft.Json 13.0.3 déjà audité. Les autres nouvelles
dépendances nécessaires à ce projet ont passé la vérification NuGet des signatures.
La suite générale, les tests de persistance de configuration et les tests NTRIP
n’ont pas été exécutés lors de cette validation ciblée.

## Limites restantes

La réception sur la tablette, le comportement en arrière-plan et la précision réelle
avec le ZED-F9P restent à tester. Les tests TCP utilisaient uniquement un serveur
local simulé, sans récepteur ni matériel d’autoguidage connecté.

SkiaSharp reste en version 3.119.4 : sa migration hors de la branche non maintenue,
signalée dans [SUPPLY_CHAIN_REVIEW.md](SUPPLY_CHAIN_REVIEW.md), n’a pas été incluse
dans ce build de test autorisé. Voir [GNSS_MASTER_TCP.md](GNSS_MASTER_TCP.md) pour
les réglages du récepteur et les limites des données GGA/RMC.
