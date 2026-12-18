# Vérification de la chaîne d’approvisionnement — 10 octobre 2026

## Résultat

**Aucune différence de contenu suspecte n’a été trouvée entre les composants locaux
contrôlés et leurs distributions officielles.** Cela apporte une vérification de
provenance et d’intégrité, pas une garantie d’absence de code malveillant chez un
éditeur ou dans une dépendance.

Deux points nécessitent une suite avant de considérer l’environnement à jour :

1. **Microsoft OpenJDK 17.0.14+7 est authentique mais ancien et concerné par des
   vulnérabilités publiées.** Remplacer ce JDK par une version 17 maintenue et corrigée
   avant la prochaine compilation, puis vérifier cette nouvelle distribution.
2. **SkiaSharp 3.119.4 est authentique mais appartient à une branche hors support.**
   Prévoir une migration vers une branche maintenue, avec validation de compatibilité
   des paquets managés et natifs sur les plateformes du projet. L’audit NuGet ne signale
   pas de vulnérabilité applicable à cette version ; cela ne suffit pas à établir
   l’absence de vulnérabilités dans les sous-composants natifs.

Aucune compilation, restauration de paquets, installation, signature d’APK ou
exécution de l’application n’a été effectuée pendant cet audit. Les archives ont été
téléchargées comme données, puis lues avec les outils système et du Python standard
écrit pour cette vérification. Aucun exécutable des archives n’a été lancé.

## Contrôles d’intégrité effectués

| Composant | Comparaison | Résultat |
|---|---|---|
| SDK .NET 10.0.401, runtime 10.0.12 | Archive Microsoft avec SHA-512 publié, puis 4 906 fichiers installés | Identiques, aucun fichier attendu manquant |
| Microsoft OpenJDK 17.0.14+7, macOS ARM64 | Archive Microsoft avec SHA-256 publié, puis 455 fichiers installés | Identiques, aucun fichier supplémentaire |
| Android Platform 36 révision 2 | Archive Google, empreinte du catalogue officiel, 11 342 fichiers | Identiques |
| Android Build Tools 36.0.0 | Archive Google, empreinte du catalogue officiel, 169 fichiers | Identiques |
| Android Command-line Tools 19.0 | Archive Google, empreinte du catalogue officiel, 108 fichiers | Identiques |
| Android Platform Tools 36.0.0 | Distribution de cette version sur `dl.google.com`, 12 fichiers | Identiques ; comparaison HTTPS directe, pas d’empreinte historique indépendante |
| 32 packs de workloads .NET/Android installés | Archives NuGet officielles, comparaison des archives conservées et des fichiers extraits | Identiques, y compris bibliothèques natives, tâches de compilation et anciens packs .NET 9 |
| Template Android 36.1.2 | Archive locale comparée au paquet NuGet officiel | Identique |
| 23 paquets NuGet du cache, dont les 21 dépendances Android résolues | Archives officielles et 645 fichiers extraits | Identiques, aucune charge utile supplémentaire |
| CanvasKit 0.41.1, JavaScript et WASM embarqués | Archive npm, intégrité SHA-512 du registre, comparaison des fichiers `package/bin/` | Identiques |
| `libSkiaSharp.so`, ARM, ARM64, x86 et x64 | Comparaison avec `SkiaSharp.NativeAssets.Android` 3.119.4 officiel | Identiques |

Au total, **20 589 fichiers des outils** ont été comparés, en plus des 645 fichiers des
paquets applicatifs et des deux fichiers CanvasKit. Les liens symboliques de l’archive
SDK ont aussi été comparés. Les fichiers supplémentaires observés sont les archives
de packs conservées, les packs installés contrôlés séparément et les métadonnées
d’installation des workloads/SDK (`package.xml`, marqueurs d’installation).

NuGet omet normalement les métadonnées OPC des archives (`_rels`,
`[Content_Types].xml`, propriétés de paquet). Leur absence dans le cache extrait
n’est pas une différence de charge utile. La casse normalisée des noms `.nuspec`
sur le système de fichiers macOS a également été prise en compte.

Google publie des SHA-1 pour les trois archives SDK contrôlées dans son catalogue.
Ces empreintes ont été vérifiées, puis les fichiers locaux comparés en SHA-256 avec
le contenu des archives récupérées par HTTPS. Cela ne constitue pas une validation
indépendante de signatures d’auteur. Les signatures NuGet n’ont pas été validées par
une chaîne de certificats séparée ; la vérification repose sur l’identité des octets
avec ceux servis par NuGet officiel.

## Vulnérabilités connues consultées

### Dépendances NuGet et runtime

Le [flux officiel de vulnérabilités NuGet](https://api.nuget.org/v3/vulnerabilities/index.json)
a été téléchargé : base du 6 octobre 2026 et mise à jour du 10 octobre 2026 à 11:48 UTC.
Les identifiants et versions réellement résolus ont été confrontés aux plages affectées.

- Aucun avis applicable aux **21 dépendances Android résolues** n’a été trouvé dans
  ce flux. Les deux paquets supplémentaires du cache (SkiaSharp macOS/Windows) n’ont
  pas non plus d’avis applicable dans ce flux.
- L’avis Newtonsoft.Json `GHSA-5crp-9r3c-p9vr` concerne les versions antérieures à
  13.0.1 ; le cache contient 13.0.3.
- L’avis SkiaSharp `GHSA-j7hp-h8jx-5ppr` couvre `[2.0.0, 2.88.6)` ; le cache contient
  3.119.4.
- Les avis trouvés pour les runtimes Mono Android couvrent `[6.0.0, 6.0.3)` ; les
  versions installées 9.0.20 et 10.0.12 sont en dehors de ces plages.
- Le SDK 10.0.401 et le runtime 10.0.12 correspondent à la dernière version de la
  branche 10 publiée dans les métadonnées Microsoft consultées. Microsoft décrit
  10.0.12 comme une [mise à jour de sécurité](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

### JDK : vulnérabilités confirmées dans la version de base

L’[avis OpenJDK du 15 avril 2025](https://openjdk.org/groups/vulnerability/advisories/2025-04-15)
inclut 17.0.14 dans les versions affectées et mentionne notamment :

- `CVE-2025-21587`, bibliothèque TLS, CVSS 7,4 ;
- `CVE-2025-30698`, composant graphique 2D, CVSS 5,6 ;
- `CVE-2025-30691`, compilateur HotSpot, CVSS 4,8.

Les [notes Microsoft OpenJDK](https://learn.microsoft.com/en-us/java/openjdk/release-notes)
documentent les versions de maintenance suivantes. Ce constat justifie une mise à
jour du JDK ; il ne démontre pas que ces failles sont exploitables dans notre commande
de compilation. Aucun exploit n’a été essayé. Le JDK est un outil du Mac : il n’est
pas embarqué tel quel dans l’APK Android.

### Bibliothèques graphiques

La [documentation de maintenance SkiaSharp](https://mono.github.io/SkiaSharp/docs/releases/index.html)
classe explicitement la branche 3.119.x hors support. L’absence d’alerte NuGet ne
remplace donc pas une mise à jour ou une analyse des correctifs natifs pertinents.

La [requête GitHub Advisory Database pour CanvasKit 0.41.1](https://api.github.com/advisories?ecosystem=npm&affects=canvaskit-wasm%400.41.1&per_page=100)
n’a renvoyé aucun avis. Le registre npm propose désormais 0.42.0. Ce changement de
version n’est pas, à lui seul, une preuve de faille dans 0.41.1. Les CVE génériques de
Chrome/Skia ne peuvent pas être attribuées automatiquement à ce WASM sans vérifier le
commit natif, les options de compilation et les fonctionnalités exposées.

## Portée et limites

- Les références ont été obtenues sur les domaines officiels Microsoft, Google,
  NuGet et npm. Leur compromission éventuelle n’est pas exclue par une comparaison
  avec leurs propres distributions. Aucun rebuild reproductible depuis les sources
  amont n’a été réalisé.
- Il ne s’agit pas d’une rétro-ingénierie complète, d’un scan antivirus ni d’une
  cartographie exhaustive des CVE de toutes les bibliothèques natives statiquement
  liées ou des dépendances Java incorporées dans les outils. Les notes Android
  consultées ne permettent pas de certifier tous ces sous-composants sans SBOM.
- Les recherches initiales dans le code source n’ont pas révélé de mécanisme suspect,
  mais ne constituent pas une preuve formelle d’absence de code malveillant.
- Les paquets propres aux tests ne sont pas encore restaurés et restent à contrôler
  avant leur exécution. L’Android/WebView de la tablette n’a pas été inspecté.
- Le nouvel APK n’est pas encore construit : son contenu final et sa signature
  doivent être vérifiés après compilation. Les sorties d’une ancienne compilation
  ne sont pas une preuve pour le futur APK.
- Ce rapport constate l’état présent : une future restauration ou mise à jour peut
  changer les dépendances. Un verrouillage des versions résolues et du SDK rendrait
  les builds suivants plus reproductibles.

## Traces et références d’intégrité

Les [résultats structurés](security/supply-chain-2026-10-10.json) contiennent les
versions, URL de référence, empreintes SHA-256, nombres de fichiers comparés et
résultats des comparaisons. Les archives de référence et résultats détaillés sont
conservés dans `/private/tmp/agopenweb-supply-audit` ; ce répertoire temporaire peut
être supprimé par le système.

Références supplémentaires :

- [Métadonnées de distribution .NET 10 et SHA-512](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)
- [Anciennes distributions Microsoft OpenJDK et empreintes](https://learn.microsoft.com/en-us/java/openjdk/older-releases)
- [Catalogue officiel Android SDK](https://dl.google.com/android/repository/repository2-3.xml)
- [Notes Android Platform Tools](https://developer.android.com/tools/releases/platform-tools)
- [Métadonnées npm CanvasKit](https://registry.npmjs.org/canvaskit-wasm)

La sécurité réseau de la tablette reste hors du blocage demandé par l’utilisateur,
qui prévoit un hotspot privé. Elle ne change pas les résultats de cet audit.
