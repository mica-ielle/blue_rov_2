using System.Collections.Generic;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using RosMessageTypes.Nav;
using RosMessageTypes.Geometry;

// Reçoit l'odométrie Gazebo et applique une pose interpolée au BlueROV2 dans Unity.
public sealed class OdomPrinter : MonoBehaviour
{
    public string odomTopic = "/bluerov2/odom";
    [Min(0.05f)] public float intervalleConsole = 1f;
    [Min(0.03f)] public float delaiInterpolation = 0.10f;
    [Tooltip("Décalage entre l'avant URDF (+X) et l'avant du modèle Unity (+Z).")]
    public float decalageAxeAvantDegres = 90f;
    public bool convertirENUversUnity = true;

    private struct PoseEchantillon
    {
        public float temps;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 vitesse;
        public Vector3 vitesseAngulaire;
    }

    private const int TailleTamponMax = 32;
    private const float ExtrapolationMax = 0.08f;
    private readonly List<PoseEchantillon> tampon = new List<PoseEchantillon>(TailleTamponMax);
    private Rigidbody corps;
    private PilotageROV pilotage;
    private float prochainLog;
    private int messagesRecus;

    private void Start()
    {
        corps = GetComponent<Rigidbody>();
        pilotage = GetComponent<PilotageROV>();
        if (corps != null)
        {
            corps.isKinematic = true;
            corps.interpolation = RigidbodyInterpolation.Interpolate;
        }
        if (pilotage != null) pilotage.rosPoseAuthority = true;

        OmbilicalDynamique cable = FindAnyObjectByType<OmbilicalDynamique>(FindObjectsInactive.Include);
        if (cable != null) cable.simulerTension = false;

        ROSConnection ros = ROSConnection.GetOrCreateInstance();
        if (ros == null)
        {
            Debug.LogError("[OdomPrinter] ROSConnection indisponible.");
            enabled = false;
            return;
        }
        ros.Subscribe<OdometryMsg>(odomTopic, AfficherOdometry);
        Debug.Log($"[OdomPrinter] Abonné à {odomTopic}; axes URDF +X alignés avec l'avant Unity +Z, interpolation {delaiInterpolation:F2} s.");
    }

    private void AfficherOdometry(OdometryMsg odom)
    {
        Quaternion rotation = ConvertirRotation(odom.pose.pose.orientation);
        Vector3 position = ConvertirPosition(odom.pose.pose.position.x, odom.pose.pose.position.y, odom.pose.pose.position.z);

        // nav_msgs/Odometry exprime twist dans le repère enfant (base_link, FLU).
        // Conversion FLU -> RUF, puis vers le repère monde Unity.
        var v = odom.twist.twist.linear;
        var w = odom.twist.twist.angular;
        Vector3 vitesseLocale = new Vector3(-(float)v.y, (float)v.z, (float)v.x);
        // Une vitesse angulaire est un pseudo-vecteur : le changement de chiralité inverse le signe.
        Vector3 vitesseAngulaireLocale = new Vector3((float)w.y, -(float)w.z, -(float)w.x);
        Vector3 vitesseMonde = rotation * vitesseLocale;
        Vector3 vitesseAngulaireMonde = rotation * vitesseAngulaireLocale;
        float maintenant = Time.unscaledTime;

        // Un saut temporel important signale une reconnexion : on repart d'un tampon propre.
        if (tampon.Count > 0 && maintenant - tampon[tampon.Count - 1].temps > 0.5f)
            tampon.Clear();

        tampon.Add(new PoseEchantillon
        {
            temps = maintenant,
            position = position,
            rotation = rotation,
            vitesse = vitesseMonde,
            vitesseAngulaire = vitesseAngulaireMonde
        });
        if (tampon.Count > TailleTamponMax) tampon.RemoveAt(0);
        messagesRecus++;

        if (pilotage != null) pilotage.RecevoirVitesseROS(vitesseMonde, vitesseAngulaireMonde);
        if (Time.unscaledTime < prochainLog) return;
        prochainLog = Time.unscaledTime + Mathf.Max(0.05f, intervalleConsole);
        var p = odom.pose.pose.position;
        Debug.Log($"[GAZEBO → UNITY] {odomTopic} #{messagesRecus} | position ENU=({p.x:F2}, {p.y:F2}, {p.z:F2}) m | position Unity={position:F2} | vitesse Unity={vitesseMonde:F2} m/s");
    }

    private Vector3 ConvertirPosition(double x, double y, double z)
    {
        // Gazebo ENU (Est, Nord, Haut) -> Unity (droite, avant, haut).
        return convertirENUversUnity
            ? new Vector3((float)x, (float)z, (float)y)
            : new Vector3((float)x, (float)y, (float)z);
    }

    private Quaternion ConvertirRotation(QuaternionMsg q)
    {
        Quaternion rotationMonde = convertirENUversUnity
            ? new Quaternion(-(float)q.x, -(float)q.z, -(float)q.y, (float)q.w)
            : new Quaternion((float)q.x, (float)q.y, (float)q.z, (float)q.w);
        // Le repère base_link a +X vers l'avant ; le modèle Unity a +Z vers l'avant.
        return rotationMonde * Quaternion.Euler(0f, decalageAxeAvantDegres, 0f);
    }

    private void FixedUpdate()
    {
        if (tampon.Count == 0) return;
        float tempsPresentation = Time.unscaledTime - Mathf.Max(0.03f, delaiInterpolation);

        // Garde deux échantillons autour du temps d'affichage : l'interpolation reste fluide
        // malgré les variations de cadence de Gazebo et du transport ROS-TCP.
        while (tampon.Count > 2 && tampon[1].temps <= tempsPresentation)
            tampon.RemoveAt(0);

        PoseEchantillon a = tampon[0];
        Vector3 position;
        Quaternion rotation;
        if (tampon.Count > 1 && tempsPresentation <= tampon[1].temps)
        {
            PoseEchantillon b = tampon[1];
            float duree = b.temps - a.temps;
            float t = duree > 0.0001f ? Mathf.Clamp01((tempsPresentation - a.temps) / duree) : 1f;
            position = Vector3.Lerp(a.position, b.position, t);
            rotation = Quaternion.Slerp(a.rotation, b.rotation, t);
        }
        else
        {
            PoseEchantillon dernier = tampon[tampon.Count - 1];
            float avance = Mathf.Clamp(tempsPresentation - dernier.temps, 0f, ExtrapolationMax);
            position = dernier.position + dernier.vitesse * avance;
            float vitesseAngulaire = dernier.vitesseAngulaire.magnitude;
            rotation = vitesseAngulaire > 0.001f
                ? Quaternion.AngleAxis(vitesseAngulaire * avance * Mathf.Rad2Deg, dernier.vitesseAngulaire / vitesseAngulaire) * dernier.rotation
                : dernier.rotation;
        }

        if (corps != null && corps.isKinematic)
        {
            corps.MovePosition(position);
            corps.MoveRotation(rotation);
        }
        else transform.SetPositionAndRotation(position, rotation);
    }
}
