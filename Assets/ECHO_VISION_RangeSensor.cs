using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public class ECHO_VISION_RangeSensor : MonoBehaviour
{
    public struct ObstacleDetection
    {
        public GameObject Target { get; private set; }
        public string ObjectName => Target != null ? Target.name : string.Empty;
        public float Distance { get; private set; }
        public float Angle { get; private set; }
        public string Status { get; private set; }
        public float PreviousDistance { get; private set; }
        public float DistanceChange { get; private set; }
        public float AngleChange { get; private set; }
        public float RadialMotion { get; private set; }

        public ObstacleDetection(GameObject target, float distance, float angle, string status,
            float previousDistance, float distanceChange, float angleChange, float radialMotion)
        {
            Target = target;
            Distance = distance;
            Angle = angle;
            Status = status;
            PreviousDistance = previousDistance;
            DistanceChange = distanceChange;
            AngleChange = angleChange;
            RadialMotion = radialMotion;
        }
    }

    public string CurrentObject { get; private set; } = "";
    public float CurrentDistance { get; private set; } = -1f;
    public float CurrentAngle { get; private set; } = -1f;
    public IReadOnlyList<ObstacleDetection> ObstacleDetections => obstacleDetections;
    public bool FreeSpaceClear { get; private set; } = true;

    public int FrameWidth => latestCameraFrame != null ? latestCameraFrame.width : 0;
    public int FrameHeight => latestCameraFrame != null ? latestCameraFrame.height : 0;
    public int FrameId { get; private set; }
    public double FrameCaptureTimestamp { get; private set; }

    public bool GroundDetected { get; private set; }
    public bool GroundTraversable { get; private set; }
    public float GroundDistance { get; private set; } = -1f;

    public float MaxDistance => maxDistance;
    public float SampleRate => sampleRate;
    public LayerMask DetectionLayers => detectionLayers;
    public float HorizontalSpread => horizontalSpread;
    public float VerticalSpread => verticalSpread;
    public int ObstacleRayCount => 7;
    public int LowerObstacleRayCount => 3;
    public float DistanceNoiseAmplitude => distanceNoiseAmplitude;

    [Header("ECHO VISION Range Sensor")]
    [SerializeField] private float maxDistance = 4f;
    [SerializeField] private float sampleRate = 20f;
    [SerializeField] private LayerMask detectionLayers = ~0;

    [Header("Perception Coverage")]
    [SerializeField] private float horizontalSpread = 15f;
    [SerializeField] private float verticalSpread = 20f;
    [SerializeField, Min(0f)] private float distanceNoiseAmplitude = 0.05f;

    [Header("Ground Detection")]
    [SerializeField] private float groundAngle = 30f;
    [SerializeField] private float groundHorizontalSpread = 8f;

    private float nextSampleTime;
    private int noiseSampleIndex;
    private Camera cameraFrameSource;
    private RenderTexture latestCameraFrame;
    private int lastCapturedFrame = -1;
    private bool groundPlaneKnown;
    private Vector3 groundPlanePoint;
    private Vector3 groundPlaneNormal = Vector3.up;

    private readonly Dictionary<GameObject, ObstacleDetection> obstacleHitsByObject =
        new Dictionary<GameObject, ObstacleDetection>();
    private readonly List<ObstacleDetection> obstacleDetections = new List<ObstacleDetection>();
    private readonly Dictionary<GameObject, PreviousObstacleState> previousObstacleDetections =
        new Dictionary<GameObject, PreviousObstacleState>();
    private readonly HashSet<GameObject> currentObstacleTargets = new HashSet<GameObject>();

    private string lastFreeSpaceState = "";
    private string lastGroundState = "";
    private string lastTraversabilityState = "";

    private void Update()
    {
        if (Time.time < nextSampleTime)
            return;

        nextSampleTime = Time.time + (1f / sampleRate);

        ScanEnvironment();
        ScanGround();
    }

    private void OnEnable()
    {
        cameraFrameSource = GetComponent<Camera>();
        latestCameraFrame = cameraFrameSource != null ? cameraFrameSource.targetTexture : null;
        RenderPipelineManager.endCameraRendering += OnCameraRendered;
    }

    private void OnDisable()
    {
        RenderPipelineManager.endCameraRendering -= OnCameraRendered;
    }

    private void OnPostRender()
    {
        RecordCameraFrame(cameraFrameSource);
    }

    private void OnCameraRendered(ScriptableRenderContext context, Camera renderedCamera)
    {
        RecordCameraFrame(renderedCamera);
    }

    private void RecordCameraFrame(Camera renderedCamera)
    {
        if (renderedCamera == null || renderedCamera != cameraFrameSource || renderedCamera.targetTexture == null ||
            lastCapturedFrame == Time.frameCount)
            return;

        latestCameraFrame = renderedCamera.targetTexture;
        FrameId++;
        FrameCaptureTimestamp = Time.unscaledTimeAsDouble;
        lastCapturedFrame = Time.frameCount;
    }

    public RenderTexture GetLatestFrame()
    {
        return latestCameraFrame;
    }

    private void ScanEnvironment()
    {
        obstacleHitsByObject.Clear();

        for (int rayIndex = 0; rayIndex < ObstacleRayCount; rayIndex++)
            ScanObstacleRay(GetObstacleRayDirection(rayIndex));

        for (int side = -1; side <= 1; side++)
        {
            Vector3 lowerDirection = transform.rotation *
                                     (Quaternion.Euler(30f, side * horizontalSpread, 0f) * Vector3.forward);
            ScanObstacleRay(lowerDirection);
        }

        int currentNoiseSample = noiseSampleIndex++;
        float noise = GetDeterministicDistanceNoise(currentNoiseSample);
        obstacleDetections.Clear();
        foreach (ObstacleDetection hit in obstacleHitsByObject.Values)
        {
            float measuredDistance = Mathf.Clamp(hit.Distance + noise, 0f, maxDistance);
            obstacleDetections.Add(new ObstacleDetection(
                hit.Target, measuredDistance, hit.Angle, "New", -1f, 0f, 0f, 0f));
        }
        obstacleDetections.Sort((left, right) => left.Distance.CompareTo(right.Distance));

        // Publish the latest obstacle result
        // for the ECHO VISION perception layer.
        if (obstacleDetections.Count == 0)
        {
            CurrentObject = "";
            CurrentDistance = -1f;
            CurrentAngle = -1f;
        }
        else
        {
            ObstacleDetection nearest = obstacleDetections[0];
            CurrentObject = nearest.ObjectName;
            CurrentDistance = nearest.Distance;
            CurrentAngle = nearest.Angle;
        }

        FreeSpaceClear = obstacleDetections.Count == 0;
        string freeSpaceState = FreeSpaceClear ? "Clear" : "Blocked";
        if (freeSpaceState != lastFreeSpaceState)
        {
            Debug.Log($"ECHO VISION | FreeSpace: {freeSpaceState}");
            lastFreeSpaceState = freeSpaceState;
        }

        UpdateObstacleResult(Time.unscaledTime);
    }

    private void ScanObstacleRay(Vector3 direction)
    {
        if (!Physics.Raycast(transform.position, direction, out RaycastHit hit, maxDistance,
                detectionLayers, QueryTriggerInteraction.Ignore))
        {
            Debug.DrawRay(transform.position, direction * maxDistance, Color.green, 0.05f);
            return;
        }

        Debug.DrawRay(transform.position, direction * hit.distance, Color.red, 0.05f);
        if (!IsObstacleSurface(hit))
            return;

        Vector3 horizontalForward = Vector3.ProjectOnPlane(transform.forward, Vector3.up);
        Vector3 horizontalRay = Vector3.ProjectOnPlane(direction, Vector3.up);
        float hitAngle = Vector3.SignedAngle(horizontalForward, horizontalRay, Vector3.up);
        GameObject target = hit.collider.gameObject;
        if (!obstacleHitsByObject.TryGetValue(target, out ObstacleDetection existing) ||
            hit.distance < existing.Distance)
        {
            obstacleHitsByObject[target] = new ObstacleDetection(
                target, hit.distance, hitAngle, "New", -1f, 0f, 0f, 0f);
        }
    }

    private bool IsObstacleSurface(RaycastHit hit)
    {
        if (hit.normal.y < 0.7f)
            return true;

        return groundPlaneKnown && HeightAboveGround(hit.point) > 0.1f;
    }

    private float HeightAboveGround(Vector3 point)
    {
        if (!groundPlaneKnown || Mathf.Abs(groundPlaneNormal.y) < 0.0001f)
            return 0f;

        float groundY = groundPlanePoint.y -
                        (groundPlaneNormal.x * (point.x - groundPlanePoint.x) +
                         groundPlaneNormal.z * (point.z - groundPlanePoint.z)) / groundPlaneNormal.y;
        return point.y - groundY;
    }

    private Vector3 GetObstacleRayDirection(int rayIndex)
    {
        if (rayIndex == 0)
            return transform.forward;

        float angle = (rayIndex - 1) * 60f * Mathf.Deg2Rad;
        float horizontalAngle = Mathf.Cos(angle) * horizontalSpread;
        float verticalAngle = Mathf.Sin(angle) * verticalSpread;
        return transform.rotation *
               (Quaternion.Euler(-verticalAngle, horizontalAngle, 0f) * Vector3.forward);
    }

    private float GetDeterministicDistanceNoise(int sampleIndex)
    {
        return distanceNoiseAmplitude * Mathf.Sin((sampleIndex + 1) * 2.39996323f);
    }

    public void ResetDistanceNoiseSequence()
    {
        noiseSampleIndex = 0;
    }

    private void ScanGround()
    {
        float nearestGroundDistance = maxDistance;
        bool groundDetected = false;
        bool groundTraversable = false;
        bool foundGroundPlaneCandidate = false;
        RaycastHit groundPlaneCandidate = default;

        for (int x = -1; x <= 1; x++)
        {
            float horizontalAngle =
                x * groundHorizontalSpread;

            Quaternion rotation =
                Quaternion.Euler(
                    groundAngle,
                    horizontalAngle,
                    0f
                );

            Vector3 direction =
                transform.rotation * (rotation * Vector3.forward);

            if (Physics.Raycast(
                transform.position,
                direction,
                out RaycastHit hit,
                maxDistance,
                detectionLayers,
                QueryTriggerInteraction.Ignore))
            {
                Debug.DrawRay(
                    transform.position,
                    direction * hit.distance,
                    Color.blue,
                    0.05f
                );

                if (hit.normal.y > 0f)
                {
                    float heightAboveCachedGround = HeightAboveGround(hit.point);
                    bool atOrBelowGroundPlane = !groundPlaneKnown || heightAboveCachedGround <= 0.1f;
                    if (atOrBelowGroundPlane)
                    {
                        groundDetected = true;
                        if (!foundGroundPlaneCandidate || hit.point.y < groundPlaneCandidate.point.y)
                        {
                            groundPlaneCandidate = hit;
                            foundGroundPlaneCandidate = true;
                        }
                        if (hit.distance < nearestGroundDistance)
                        {
                            nearestGroundDistance = hit.distance;
                        }
                        if (hit.normal.y >= 0.7f)
                            groundTraversable = true;
                    }
                }
            }
        }

        if (foundGroundPlaneCandidate &&
            (!groundPlaneKnown || groundPlaneCandidate.point.y < groundPlanePoint.y - 0.1f ||
             Mathf.Abs(HeightAboveGround(groundPlaneCandidate.point)) <= 0.1f))
        {
            groundPlanePoint = groundPlaneCandidate.point;
            groundPlaneNormal = groundPlaneCandidate.normal;
            groundPlaneKnown = true;
        }

        // Publish the latest ground result
        // for the ECHO VISION perception layer.
        GroundDetected = groundDetected;
        GroundTraversable = groundDetected && groundTraversable;

        GroundDistance =
            groundDetected
                ? nearestGroundDistance
                : -1f;

        string groundState = groundDetected ? "Detected" : "NotDetected";

        if (groundState != lastGroundState)
        {
            if (groundDetected)
            {
                Debug.Log(
                    $"ECHO VISION | Ground: Detected | " +
                    $"Distance: {nearestGroundDistance:F2} m"
                );
            }
            else
            {
                Debug.Log(
                    "ECHO VISION | Ground: NotDetected"
                );
            }

            lastGroundState = groundState;
        }

        string traversabilityState = GroundTraversable ? "Yes" : "No";
        if (traversabilityState != lastTraversabilityState)
        {
            Debug.Log($"ECHO VISION | Traversable: {traversabilityState}");
            lastTraversabilityState = traversabilityState;
        }
    }

    private void UpdateObstacleResult(float scanTime)
    {
        currentObstacleTargets.Clear();
        for (int i = 0; i < obstacleDetections.Count; i++)
        {
            ObstacleDetection current = obstacleDetections[i];
            GameObject target = current.Target;
            if (target == null)
                continue;

            currentObstacleTargets.Add(target);
            if (previousObstacleDetections.TryGetValue(target, out PreviousObstacleState previous))
            {
                float frameTime = Mathf.Max(scanTime - previous.ScanTime, 1f / sampleRate);
                float distanceChange = current.Distance - previous.Detection.Distance;
                float angleChange = current.Angle - previous.Detection.Angle;
                float radialMotion = distanceChange / frameTime;
                current = new ObstacleDetection(target, current.Distance, current.Angle, "Tracked",
                    previous.Detection.Distance, distanceChange, angleChange, radialMotion);
            }
            obstacleDetections[i] = current;

            if (current.Status == "Tracked")
            {
                Debug.Log(
                    $"ECHO VISION | OBSTACLE | {current.ObjectName} | " +
                    $"{current.PreviousDistance:F2} m -> {current.Distance:F2} m | " +
                    $"Δdistance {current.DistanceChange:+0.00;-0.00;0.00} m | " +
                    $"Δangle {current.AngleChange:+0.0;-0.0;0.0}° | " +
                    $"{current.RadialMotion:+0.00;-0.00;0.00} m/s | Tracked");
            }
            else
            {
                Debug.Log(
                    $"ECHO VISION | OBSTACLE | {current.ObjectName} | " +
                    $"{current.Distance:F2} m | {current.Angle:+0.0;-0.0;0.0}° | New");
            }
        }

        bool lostAny = false;
        foreach (KeyValuePair<GameObject, PreviousObstacleState> previous in previousObstacleDetections)
        {
            if (previous.Key == null || currentObstacleTargets.Contains(previous.Key))
                continue;

            lostAny = true;
            Debug.Log($"ECHO VISION | OBSTACLE | {previous.Key.name} | Lost");
        }

        previousObstacleDetections.Clear();
        foreach (ObstacleDetection detection in obstacleDetections)
        {
            if (detection.Target != null)
                previousObstacleDetections[detection.Target] = new PreviousObstacleState(detection, scanTime);
        }

        if (obstacleDetections.Count == 0 && lostAny)
            Debug.Log("ECHO VISION | PATH CLEAR");
    }

    private readonly struct PreviousObstacleState
    {
        public readonly ObstacleDetection Detection;
        public readonly float ScanTime;

        public PreviousObstacleState(ObstacleDetection detection, float scanTime)
        {
            Detection = detection;
            ScanTime = scanTime;
        }
    }
}
