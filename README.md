# BLUE ROV

Projet Unity de simulation sous-marine autour d'un **BlueROV2**, d'un parc de six éoliennes offshore et d'une plateforme de mise à l'eau avec câble de récupération de 300 m.

## Démarrage rapide

- Ouvrir le dossier du dépôt dans Unity Hub avec **Unity 6.6 (6000.6.2f1)**.
- Ouvrir `Assets/Scenes/BlueROV.unity` et attendre la fin de l'import des assets et de la compilation.
- Cliquer sur **Play**. La scène comprend le BlueROV2, le ponton, la rampe et le câble connecté au treuil.
- Les outils de génération de scène sont dans le menu **BLUE ROV**. Le **Lot 5** ajoute ou reconstruit la plateforme, le treuil et le raccordement du câble. La scène principale se met à niveau à son ouverture si l'ancienne version du montage est détectée.

Le projet utilise **URP** et le **Input System**. Les dépendances sont listées dans `Packages/manifest.json`.

## Connexion Gazebo / ROS 2

Le projet inclut le package Unity **ROS-TCP-Connector** et `Assets/Scripts/BlueROV2RosBridge.cs`. Le Lot 5 ajoute le composant à la racine `BlueROV2`. La passerelle reçoit l'odométrie, la pose de vérité terrain, les joints, l'IMU, l'image, le sonar, les nuages de points, TF, l'horloge et le courant. Elle peut publier les six efforts de propulseurs (N), le tilt de caméra (rad), et facultativement le courant marin.

Pour connecter les simulations :

1. Sur la machine ROS 2/Gazebo, construire et lancer le **ROS-TCP-Endpoint** compatible ROS 2. Exemple d'exécution après compilation du workspace : `ros2 run ros_tcp_endpoint default_server_endpoint --ros-args -p ROS_IP:=<IP_DE_LA_MACHINE_ROS> -p ROS_TCP_PORT:=10000`.
2. Dans Unity, ouvrir **Robotics > ROS Settings**, choisir le protocole **ROS 2**, puis saisir l'adresse IP de la machine ROS et le port `10000`.
3. Lancer Unity en Play et démarrer Gazebo avec les topics affichés dans le composant `BlueROV2RosBridge`. Vérifier les noms/types réels avec `ros2 topic list -t`.
4. Le pont publie les efforts Float64 des six propulseurs sur `/bluerov2/cmd_thruster1` à `6` à 20 Hz. Les touches sont lues par `PilotageROV`; au repos, les efforts retombent à zéro. En mode synchronisé, la pose Gazebo pilote le modèle Unity et la physique locale du ROV est désactivée.

### Repères et lissage

- Les positions ENU de Gazebo sont converties vers Unity : X Est → X, Y Nord → Z, Z Haut → Y.
- Le `base_link` URDF a son avant sur +X, tandis que le modèle Unity a son avant sur +Z. La passerelle applique un décalage de lacet de 90° et convertit les vitesses du repère enfant FLU vers le repère du modèle Unity.
- `OdomPrinter` conserve un tampon de poses et interpole avec un délai de 100 ms pour lisser les variations de cadence ROS-TCP. Il extrapole au plus 80 ms lors d'un bref retard réseau.
- Le flux caméra réutilise la même texture tant que résolution et encodage restent identiques; chaque message met à jour son contenu.

Si Gazebo emploie un repère différent, adapter les conversions dans `OdomPrinter.cs` et `BlueROV2RosBridge.cs`. Les types standards utilisés sont `std_msgs/Float64`, `geometry_msgs/Vector3`, `nav_msgs/Odometry`, `sensor_msgs/*`, `tf2_msgs/TFMessage` et `rosgraph_msgs/Clock`.

Le ROV et le robot Gazebo ne doivent pas être commandés simultanément par deux pilotes indépendants. En mode synchronisé, Unity suit l'odométrie Gazebo et n'applique pas sa physique locale.

## Contenu

- Mer animée, houle, fond marin, rochers, algues, éclairage et ambiance sous-marine.
- Six éoliennes offshore avec fondations, rotors et câbles électriques.
- Modèle BlueROV2 avec six propulseurs, phares, caméras, Rigidbody et pilotage sous-marin.
- Ponton, rampe immergée, berceau, treuil et ombilical jaune connecté à l'arrière du ROV.
- Capacité de câble de **300 m** avec déploiement automatique et rappel du robot.

## Pilotage

En mode Play, cliquer d'abord dans la fenêtre **Game** pour lui donner le focus. Le pilotage passe par le clavier; les aides de maintien de profondeur et de cap sont désactivées au démarrage en mode Gazebo et peuvent être activées avec H/G.

- **Z / S** : avancer / reculer; **Q / D** : translation gauche / droite.
- **E / A** : monter / descendre; **flèches gauche / droite** : tourner.
- **C** : changer de caméra; **L** : phares.
- **H / G** : maintien de profondeur / du cap; **K** : courant.
- **R** : rappel du câble en mode Gazebo (retour au départ en physique locale); **1 à 4** : régler la puissance.
- **B** ou **R** : démarrer/arrêter le rappel du câble vers le guide en haut de la rampe. Le treuil rembobine à **3 m/s**; une touche directionnelle interrompt aussi le rappel et rend la main au pilotage. Le câble se déploie si le ROV s'éloigne, jusqu'à la limite de 300 m.
- En caméra libre : clic droit + souris pour regarder; Maj pour accélérer. Le pavé à l'écran reste utilisable dans cette vue.

Le câble est rendu par une ligne avec des points de guidage et une légère flèche. Son mécanisme de tension agit sur le Rigidbody du ROV; la bobine hélicoïdale représente le câble enroulé sur le tambour. Ce n'est pas une simulation physique de chaque brin du câble.

## Reconstruction de la scène

Dans Unity, le menu **BLUE ROV** offre ces outils d'éditeur :

1. **Lot 1 - Reconstruire la mer** : crée la scène de base et remplace la scène entière.
2. **Lot 2 - Reconstruire les éoliennes** : reconstruit le parc éolien.
3. **Lot 3 - Reconstruire le BlueROV2** : reconstruit le robot et son modèle.
4. **Lot 4 - Activer le pilotage** : ajoute le Rigidbody et les composants de commande.
5. **Lot 5 - Ajouter la rampe de lancement** : construit le ponton, la rampe, le treuil, le câble de 300 m et le rappel pilotable.

Pour refaire toute la scène, exécuter les lots dans l'ordre **1 → 2 → 3 → 4 → 5**. Le Lot 1 efface les objets des autres lots. Après avoir reconstruit le robot avec le Lot 3, relancer le Lot 5 pour replacer le ROV sur la rampe et raccorder le câble. Le Lot 5 ajoute également le pilotage s'il manque.

## Où trouver le code

- `Assets/Editor/ConstruireLot1.cs` à `ConstruireLot5.cs` : génération des éléments de scène depuis l'éditeur.
- `Assets/Scripts/PilotageROV.cs` : flottabilité, traînée, propulseurs et commandes clavier.
- `Assets/Scripts/BlueROV2RosBridge.cs` : topics ROS, conversion des axes, publication des propulseurs et texture caméra.
- `Assets/Scripts/OdomPrinter.cs` : réception de l'odométrie, conversion de pose/vitesse et interpolation du mouvement.
- `Assets/Scripts/OmbilicalDynamique.cs` : longueur de câble, tension, déploiement, bobinage et rappel.
- `Assets/Scripts/EquipementsROV.cs` : caméras et phares.
- `Assets/Scripts/Mer.cs`, `AmbianceSousMarine.cs`, `HeliceROV.cs`, `RotorEolienne.cs` : environnement, animation et équipements.
- `Assets/Shaders` : shaders de l'océan et de l'immersion.
- `Assets/Guide_Projet.md` : guide plus détaillé sur la structure, les scripts, les lots et les contrôles.

Les meshes et matériaux générés sont dans `Assets/Generated` et peuvent être recréés avec les outils de génération.

## Modèle BlueROV2 et provenance

Le modèle utilisé est issu de [`patrickelectric/bluerov_ros_playground`](https://github.com/patrickelectric/bluerov_ros_playground), dans `Assets/Models/BlueRov2.dae`. Les descriptions `BlueRov2.urdf` et `BlueRov2.urdf.xacro` sont également fournies. La scène utilise le modèle Collada DAE; les outils Unity ajoutent les points de poussée et le contrôle physique. La licence upstream et les références sont consignées dans [`Assets/Models/NOTICE_BlueROV2_ROS.md`](Assets/Models/NOTICE_BlueROV2_ROS.md).

Pour davantage de détails sur la méthode d'importation et la structure du projet, consulter [`Assets/Guide_Projet.md`](Assets/Guide_Projet.md).
