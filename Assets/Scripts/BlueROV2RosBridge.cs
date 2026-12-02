using System;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Geometry;
using RosMessageTypes.Nav;
using RosMessageTypes.Rosgraph;
using RosMessageTypes.Sensor;
using RosMessageTypes.Std;
using RosMessageTypes.Tf2;

/// <summary>
/// Passerelle ROS 2 du BlueROV2. Telemetrie Gazebo -> Unity et consignes Unity -> Gazebo.
/// Necessite ROS-TCP-Endpoint lance sur la machine ROS 2.
/// </summary>
[DisallowMultipleComponent]
public sealed class BlueROV2RosBridge : MonoBehaviour
{
    [Header("Topics ROS 2 — adaptez les noms si Gazebo utilise un namespace")]
    public string odomTopic = "/bluerov2/odom";
    public string poseGtTopic = "/bluerov2/pose_gt";
    public string jointStatesTopic = "/bluerov2/joint_states";
    public string imuTopic = "/bluerov2/imu";
    public string imageTopic = "/bluerov2/image";
    public string sonarTopic = "/bluerov2/sonar";
    public string sonarPointsTopic = "/bluerov2/sonar/points";
    public string robotDescriptionTopic = "/bluerov2/robot_description";
    public string tfTopic = "/tf";
    public string tfStaticTopic = "/tf_static";
    public string clockTopic = "/clock";
    public string oceanCurrentTopic = "/ocean_current";
    public string tiltCommandTopic = "/bluerov2/cmd_tilt";

    [Header("Commandes des propulseurs")]
    public string[] thrusterCommandTopics = {
        "/bluerov2/cmd_thruster1", "/bluerov2/cmd_thruster2",
        "/bluerov2/cmd_thruster3", "/bluerov2/cmd_thruster4",
        "/bluerov2/cmd_thruster5", "/bluerov2/cmd_thruster6"
    };
    [Tooltip("Associer les six valeurs aux topics 1..6. Les commandes sont en newtons.")]
    public int[] thrusterCommandIndex = { 0, 1, 2, 3, 4, 5 };
    [Min(0.02f)] public float publishRateHz = 20f;
    [Tooltip("Publier les consignes calculees par PilotageROV vers Gazebo.")]
    public bool publishCommands = true;
    [Tooltip("Quand actif, la pose Gazebo pilote la position Unity et la physique locale est desactivee.")]
    public bool gazeboPoseDrivesUnity = true;
    [Min(0.1f)] public float maxThrusterForceN = 40f;
    public float cameraTiltRad;
    [Range(-1.0472f, 1.0472f)] public float minTiltRad = -1.0472f;
    [Range(-1.0472f, 1.0472f)] public float maxTiltRad = 1.0472f;

    [Header("Synchronisation")]
    public Transform rovRoot;
    public Rigidbody rovBody;
    public bool smoothPose = true;
    [Min(0.1f)] public float poseLerp = 12f;
    public bool convertEnuToUnity = true;
    [Tooltip("Décalage entre base_link (+X vers l'avant) et le modèle Unity (+Z vers l'avant).")]
    public float decalageAxeAvantDegres = 90f;
    public bool usePoseGtForUnityTransform;
    [Tooltip("Publie un courant defini dans unityOceanCurrent. L'abonnement courant reste actif pour lecture/diagnostic.")]
    public bool publishOceanCurrent;
    public Vector3 unityOceanCurrent;
    public bool showHud = true;
    [Header("Journal console ROS")]
    [Tooltip("Ecrit les commandes publiées vers Gazebo et les mouvements reçus par odométrie dans la console Unity.")]
    public bool logTrafficToConsole = true;
    [Min(0.2f)] public float consoleLogInterval = 1f;

    public bool ConnectedByMessages => odomCount > 0;
    public Vector3 RosPosition { get; private set; }
    public Vector3 RosLinearVelocity { get; private set; }
    public Vector3 RosAngularVelocity { get; private set; }
    public Quaternion RosOrientation { get; private set; } = Quaternion.identity;
    public Vector3 RosAcceleration { get; private set; }
    public Vector3 OceanCurrent { get; private set; }
    public double[] JointPositions { get; private set; } = Array.Empty<double>();
    public string[] JointNames { get; private set; } = Array.Empty<string>();
    public float[] SonarRanges { get; private set; } = Array.Empty<float>();
    public int SonarPointCount { get; private set; }
    public int TfCount { get; private set; }
    public string RobotDescription { get; private set; }
    public Texture2D CameraTexture { get; private set; }
    public string CameraEncoding { get; private set; }
    public string RosClock { get; private set; } = "en attente";

    private ROSConnection ros;
    private PilotageROV pilotage;
    private float publishInterval;
    private float nextPublish;
    private int odomCount, poseCount, jointCount, imuCount, imageCount, sonarCount, pointCount, currentCount, clockCount;
    private bool hasPendingPose;
    private Vector3 pendingPosition;
    private Quaternion pendingRotation;
    private bool previousKinematic;
    private bool previousPoseAuthority;
    private OmbilicalDynamique cable;
    private bool previousCableTension;
    private bool usingGazeboPose;
    private byte[] imageBuffer;
    private int thrusterPublishCount;
    private int lastPublishedEfforts;
    private float lastOdomTime = -1f;
    private float nextTelemetryLog;
    private float nextCommandLog;
    private float nextNoOdomWarning;

    private void Awake()
    {
        if (rovRoot == null) rovRoot = transform;
        if (rovBody == null) rovBody = rovRoot.GetComponent<Rigidbody>();
        pilotage = rovRoot.GetComponent<PilotageROV>();
        cable = FindAnyObjectByType<OmbilicalDynamique>(FindObjectsInactive.Include);
        publishInterval = 1f / Mathf.Max(1f, publishRateHz);
    }

    private void Start()
    {
        ros = ROSConnection.GetOrCreateInstance();
        if (ros == null)
        {
            Debug.LogError("[BlueROV2 ROS] ROSConnection indisponible. Installez ROS-TCP-Connector.");
            enabled = false;
            return;
        }

        // Les commandes clavier doivent toujours parvenir au simulateur lorsqu'on utilise
        // cette passerelle. Une ancienne valeur sérialisée à false laissait le ROV immobile.
        if (!publishCommands)
        {
            publishCommands = true;
            Debug.LogWarning("[BlueROV2 ROS] Publication des commandes désactivée dans la scène : réactivée automatiquement.");
        }

        ros.Subscribe<OdometryMsg>(odomTopic, OnOdometry);
        ros.Subscribe<PoseArrayMsg>(poseGtTopic, OnPoseGt);
        ros.Subscribe<JointStateMsg>(jointStatesTopic, OnJointStates);
        ros.Subscribe<ImuMsg>(imuTopic, OnImu);
        ros.Subscribe<ImageMsg>(imageTopic, OnImage);
        ros.Subscribe<LaserScanMsg>(sonarTopic, OnSonar);
        ros.Subscribe<PointCloud2Msg>(sonarPointsTopic, OnSonarPoints);
        ros.Subscribe<StringMsg>(robotDescriptionTopic, m => RobotDescription = m.data);
        ros.Subscribe<TFMessageMsg>(tfTopic, OnTf);
        ros.Subscribe<TFMessageMsg>(tfStaticTopic, OnTf);
        ros.Subscribe<ClockMsg>(clockTopic, OnClock);
        ros.Subscribe<Vector3Msg>(oceanCurrentTopic, OnOceanCurrent);

        if (thrusterCommandTopics != null)
            foreach (string topic in thrusterCommandTopics)
                if (!string.IsNullOrWhiteSpace(topic)) ros.RegisterPublisher<Float64Msg>(topic);
        ros.RegisterPublisher<Float64Msg>(tiltCommandTopic);
        previousPoseAuthority = pilotage != null && pilotage.rosPoseAuthority;
        previousKinematic = rovBody != null && rovBody.isKinematic;
        previousCableTension = cable != null && cable.simulerTension;
        usingGazeboPose = gazeboPoseDrivesUnity;
        if (usingGazeboPose)
        {
            if (pilotage != null)
            {
                pilotage.rosPoseAuthority = true;
                pilotage.commandeExterne = false;
                pilotage.commande = Vector4.zero;
                // Pas de poussée de maintien automatique au démarrage : chaque mouvement
                // vient d'une touche volontaire. H et G réactivent ces aides manuellement.
                pilotage.maintienProfondeur = false;
                pilotage.maintienCap = false;
            }
            if (rovBody != null) rovBody.isKinematic = true;
            if (cable != null) cable.simulerTension = false;
        }
        if (publishOceanCurrent) ros.RegisterPublisher<Vector3Msg>(oceanCurrentTopic);

        // Le script simple reçoit l'odométrie et pilote la pose du ROV.
        if (rovRoot != null)
        {
            OdomPrinter printer = rovRoot.GetComponent<OdomPrinter>();
            if (printer == null) printer = rovRoot.gameObject.AddComponent<OdomPrinter>();
            printer.decalageAxeAvantDegres = decalageAxeAvantDegres;
            printer.convertirENUversUnity = convertEnuToUnity;
        }

        Debug.Log("[BlueROV2 ROS] Abonnements et publishers initialises. Configurez Robotics > ROS Settings (ROS 2, IP, port).");
        Debug.Log("[BlueROV2 ROS] Commandes clavier actives : publication des 6 propulseurs et du tilt.");
        if (pilotage == null) Debug.LogError("[BlueROV2 ROS] PilotageROV introuvable : commandes clavier indisponibles.");
        else if (thrusterCommandTopics == null || thrusterCommandTopics.Length == 0)
            Debug.LogError("[BlueROV2 ROS] Aucun topic de propulseur configuré : aucune commande ne peut être envoyée.");
    }

    private Vector3 RosVector(double x, double y, double z)
    {
        // Le projet Unity utilise X=Est, Y=haut, Z=nord; les topics sont ENU: X=Est, Y=nord, Z=haut.
        return convertEnuToUnity ? new Vector3((float)x, (float)z, (float)y) : new Vector3((float)x, (float)y, (float)z);
    }

    private Quaternion RosRotation(QuaternionMsg q)
    {
        Quaternion rotationMonde = convertEnuToUnity
            ? new Quaternion(-(float)q.x, -(float)q.z, -(float)q.y, (float)q.w)
            : new Quaternion((float)q.x, (float)q.y, (float)q.z, (float)q.w);
        // ROS base_link avant=+X ; modèle BlueROV2 dans Unity avant=+Z.
        return rotationMonde * Quaternion.Euler(0f, decalageAxeAvantDegres, 0f);
    }

    private void OnOdometry(OdometryMsg msg)
    {
        RosPosition = RosVector(msg.pose.pose.position.x, msg.pose.pose.position.y, msg.pose.pose.position.z);
        RosOrientation = RosRotation(msg.pose.pose.orientation);
        // twist de nav_msgs/Odometry est exprimé dans le repère enfant (base_link, FLU).
        var vitesseLocaleRos = msg.twist.twist.linear;
        var rotationLocaleRos = msg.twist.twist.angular;
        RosLinearVelocity = RosOrientation * new Vector3(-(float)vitesseLocaleRos.y, (float)vitesseLocaleRos.z, (float)vitesseLocaleRos.x);
        RosAngularVelocity = RosOrientation * new Vector3((float)rotationLocaleRos.y, -(float)rotationLocaleRos.z, -(float)rotationLocaleRos.x);
        if (pilotage != null) pilotage.RecevoirVitesseROS(RosLinearVelocity, RosAngularVelocity);
        pendingPosition = RosPosition;
        pendingRotation = RosOrientation;
        hasPendingPose = true;
        odomCount++;
        lastOdomTime = Time.unscaledTime;
    }

    private void OnPoseGt(PoseArrayMsg msg)
    {
        if (msg.poses == null || msg.poses.Length == 0) return;
        PoseMsg p = msg.poses[0];
        if (usePoseGtForUnityTransform)
        {
            pendingPosition = RosVector(p.position.x, p.position.y, p.position.z);
            pendingRotation = RosRotation(p.orientation);
            hasPendingPose = true;
        }
        poseCount++;
    }

    private void OnJointStates(JointStateMsg msg)
    {
        JointNames = msg.name ?? Array.Empty<string>();
        JointPositions = msg.position ?? Array.Empty<double>();
        jointCount++;
    }

    private void OnImu(ImuMsg msg)
    {
        RosAcceleration = RosVector(msg.linear_acceleration.x, msg.linear_acceleration.y, msg.linear_acceleration.z);
        imuCount++;
    }

    private void OnImage(ImageMsg msg)
    {
        if (msg.data == null || msg.width == 0 || msg.height == 0) return;
        CameraEncoding = msg.encoding;
        // Garde la texture des encodages RGB/RGBA courants. Les formats Bayer/YUV sont volontairement ignores.
        if (msg.encoding != "rgb8" && msg.encoding != "rgba8") return;
        TextureFormat format = msg.encoding == "rgba8" ? TextureFormat.RGBA32 : TextureFormat.RGB24;
        int channels = format == TextureFormat.RGBA32 ? 4 : 3;
        if ((ulong)msg.data.Length != (ulong)msg.width * msg.height * (uint)channels) return;
        if (CameraTexture == null || CameraTexture.width != (int)msg.width || CameraTexture.height != (int)msg.height || CameraTexture.format != format)
        {
            if (CameraTexture != null) Destroy(CameraTexture);
            CameraTexture = new Texture2D((int)msg.width, (int)msg.height, format, false);
        }
        int rowBytes = (int)msg.width * channels;
        if (imageBuffer == null || imageBuffer.Length != msg.data.Length) imageBuffer = new byte[msg.data.Length];
        int height = (int)msg.height;
        for (int row = 0; row < height; row++)
            Buffer.BlockCopy(msg.data, row * rowBytes, imageBuffer, (height - 1 - row) * rowBytes, rowBytes);
        CameraTexture.LoadRawTextureData(imageBuffer);
        CameraTexture.Apply(false, false);
        imageCount++;
    }

    private void OnSonar(LaserScanMsg msg) { SonarRanges = msg.ranges ?? Array.Empty<float>(); sonarCount++; }
    private void OnSonarPoints(PointCloud2Msg msg) { SonarPointCount = (int)msg.width * (int)msg.height; pointCount++; }
    private void OnTf(TFMessageMsg msg) { TfCount = msg.transforms == null ? 0 : msg.transforms.Length; }
    private void OnClock(ClockMsg msg) { RosClock = $"{msg.clock.sec}.{msg.clock.nanosec:D9}"; clockCount++; }
    private void OnOceanCurrent(Vector3Msg msg) { OceanCurrent = RosVector(msg.x, msg.y, msg.z); currentCount++; }

    private void FixedUpdate()
    {
        if (!usingGazeboPose || !hasPendingPose || rovRoot == null) return;
        OdomPrinter printer = rovRoot.GetComponent<OdomPrinter>();
        if (printer != null && printer.enabled) return;
        float t = smoothPose ? 1f - Mathf.Exp(-poseLerp * Time.fixedDeltaTime) : 1f;
        Vector3 p = smoothPose ? Vector3.Lerp(rovRoot.position, pendingPosition, t) : pendingPosition;
        Quaternion q = smoothPose ? Quaternion.Slerp(rovRoot.rotation, pendingRotation, t) : pendingRotation;
        if (rovBody != null && rovBody.isKinematic)
        {
            rovBody.MovePosition(p);
            rovBody.MoveRotation(q);
        }
        else rovRoot.SetPositionAndRotation(p, q);
    }
    private void Update()
    {
        JournaliserTelemetrie();
        Keyboard k = Keyboard.current;
        if (k != null)
        {
            float deltaTilt = (k.homeKey.isPressed ? 1f : 0f) - (k.endKey.isPressed ? 1f : 0f);
            cameraTiltRad = Mathf.Clamp(cameraTiltRad + deltaTilt * Time.deltaTime * 0.8f, minTiltRad, maxTiltRad);
        }
        if (ros == null || !publishCommands || Time.unscaledTime < nextPublish) return;
        nextPublish = Time.unscaledTime + publishInterval;
        if (publishOceanCurrent)
            ros.Publish(oceanCurrentTopic, new Vector3Msg(unityOceanCurrent.x, unityOceanCurrent.z, unityOceanCurrent.y));
        if (pilotage != null && thrusterCommandTopics != null)
        {
            lastPublishedEfforts = 0;
            for (int i = 0; i < thrusterCommandTopics.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(thrusterCommandTopics[i])) continue;
                int index = thrusterCommandIndex != null && i < thrusterCommandIndex.Length ? thrusterCommandIndex[i] : i;
                float force = Mathf.Clamp(pilotage.GetCommandePropulseur(index) * pilotage.pousseeMax, -maxThrusterForceN, maxThrusterForceN);
                ros.Publish(thrusterCommandTopics[i], new Float64Msg(force));
                lastPublishedEfforts++;
            }
            ros.Publish(tiltCommandTopic, new Float64Msg(Mathf.Clamp(cameraTiltRad, minTiltRad, maxTiltRad)));
            thrusterPublishCount++;
            JournaliserCommandesPubliees();
        }
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus) PublierArret();
    }

    private void OnApplicationPause(bool pauseStatus)
    {
        if (pauseStatus) PublierArret();
    }

    private void PublierArret()
    {
        if (ros == null || !publishCommands || thrusterCommandTopics == null) return;
        foreach (string topic in thrusterCommandTopics)
            if (!string.IsNullOrWhiteSpace(topic)) ros.Publish(topic, new Float64Msg(0.0));
        Debug.Log("[UNITY → GAZEBO] Arrêt de sécurité : zéro envoyé aux propulseurs (perte de focus/pause).");
    }

    private void JournaliserTelemetrie()
    {
        if (!logTrafficToConsole || Time.unscaledTime < nextTelemetryLog) return;
        OdomPrinter printer = rovRoot != null ? rovRoot.GetComponent<OdomPrinter>() : null;
        if (printer != null && printer.enabled) return;
        nextTelemetryLog = Time.unscaledTime + Mathf.Max(0.2f, consoleLogInterval);
        if (odomCount == 0 || Time.unscaledTime - lastOdomTime > 2f)
        {
            if (Time.unscaledTime >= nextNoOdomWarning)
            {
                nextNoOdomWarning = Time.unscaledTime + 5f;
                string etatTcp = ros == null ? "ROSConnection indisponible" : ros.HasConnectionError ? "erreur TCP ou endpoint injoignable" : ros.HasConnectionThread ? "thread TCP actif, attente des topics" : "thread TCP inactif";
                Debug.LogWarning($"[GAZEBO → UNITY] Aucune odométrie récente sur {odomTopic} (messages reçus: {odomCount}). État: {etatTcp}.");
            }
            return;
        }

        StringBuilder joints = new StringBuilder();
        int n = Mathf.Min(JointNames.Length, JointPositions.Length, 6);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) joints.Append(", ");
            joints.Append(JointNames[i]).Append('=').Append(JointPositions[i].ToString("F2"));
        }
        if (n == 0) joints.Append("aucun état reçu");
        string etatRos = ros == null ? "ROS indisponible" : ros.HasConnectionError ? "TCP en erreur" : ros.HasConnectionThread ? "TCP actif" : "TCP inactif";
        Debug.Log($"[GAZEBO → UNITY] {odomTopic} #{odomCount} | position Unity={RosPosition:F2} m | vitesse={RosLinearVelocity:F2} m/s | vitesse angulaire={RosAngularVelocity:F2} rad/s | pose_gt #{poseCount} | joints #{jointCount}: {joints} | IMU #{imuCount}: {RosAcceleration:F2} m/s² | {etatRos}");
    }

    private void JournaliserCommandesPubliees()
    {
        if (!logTrafficToConsole || Time.unscaledTime < nextCommandLog) return;
        nextCommandLog = Time.unscaledTime + Mathf.Max(0.2f, consoleLogInterval);
        StringBuilder commandes = new StringBuilder();
        if (pilotage != null) commandes.Append("axes ").Append(pilotage.CommandeEnCours.ToString("F2")).Append(" | ");
        for (int i = 0; i < thrusterCommandTopics.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(thrusterCommandTopics[i])) continue;
            int index = thrusterCommandIndex != null && i < thrusterCommandIndex.Length ? thrusterCommandIndex[i] : i;
            float force = Mathf.Clamp(pilotage.GetCommandePropulseur(index) * pilotage.pousseeMax, -maxThrusterForceN, maxThrusterForceN);
            if (commandes.Length > 0 && commandes[commandes.Length - 1] != ' ') commandes.Append(" | ");
            commandes.Append(thrusterCommandTopics[i]).Append('=').Append(force.ToString("F1")).Append(" N");
        }
        commandes.Append(" | ").Append(tiltCommandTopic).Append('=').Append(cameraTiltRad.ToString("F2")).Append(" rad");
        Debug.Log($"[UNITY → GAZEBO] commandes ROS publiées à {publishRateHz:F0} Hz (log limité à {1f / Mathf.Max(0.2f, consoleLogInterval):F1}/s) : {commandes}");
    }
    private void OnGUI()
    {
        if (!showHud) return;
        Matrix4x4 oldMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(.80f, .80f, 1f)) * oldMatrix;
        GUI.Box(new Rect(10, 160, 345, 116), "ROS 2 · BLUEROV2");
        GUI.Label(new Rect(20, 184, 325, 84),
            $"Odom {odomCount} · joints {jointCount} · IMU {imuCount} · image {imageCount}\n" +
            $"Sonar {sonarCount} · points {SonarPointCount} · TF {TfCount}\n" +
            $"Pose : {(usingGazeboPose ? "Gazebo" : "Unity local")} · commandes : {(publishCommands ? "actives" : "OFF")}\n" +
            $"Clavier AZERTY : ZQSD · E/A · ←/→ · Home/End inclinaison");
        if (CameraTexture != null)
        {
            Rect preview = new Rect(Screen.width - 330f, 12f, 320f, 180f);
            GUI.Box(preview, "Camera ROS 2");
            GUI.DrawTexture(new Rect(preview.x + 6f, preview.y + 22f, preview.width - 12f, preview.height - 28f), CameraTexture, ScaleMode.ScaleToFit, false);
        }
        GUI.matrix = oldMatrix;
    }

    private void OnDestroy()
    {
        if (pilotage != null) pilotage.rosPoseAuthority = previousPoseAuthority;
        if (rovBody != null) rovBody.isKinematic = previousKinematic;
        if (cable != null) cable.simulerTension = previousCableTension;
        if (CameraTexture != null) Destroy(CameraTexture);
        PublierArret();
    }
}

