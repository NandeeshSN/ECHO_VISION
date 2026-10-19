using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR
using UnityEditor.SceneManagement;
#endif

/// <summary>
/// Repeatable runtime validation of the existing ECHO-VISION raycast sensor.
/// Test geometry is created relative to this transform and removed when the run ends.
/// </summary>
public sealed class ECHO_VISION_ValidationRunner : MonoBehaviour
{
    private const int SamplesPerCase = 10;
    private const float ObstacleForwardOffset = 2.2f;
    private const float ObstacleNormalYThreshold = 0.7f;

    [SerializeField] private ECHO_VISION_RangeSensor rangeSensor;
    private float maxDistance;
    private float sampleRate;
    private LayerMask detectionLayers;
    private float horizontalSpread;
    private float verticalSpread;
    private int obstacleRayCount;
    private float distanceNoiseAmplitude;
    private float groundPlaneY;
    private Collider supportGroundCollider;

    private static readonly string[] CaseNames =
    {
        "centered_obstacle",
        "offset_obstacle",
        "ground_only",
        "no_target"
    };

    private readonly List<ColliderState> originalColliders = new List<ColliderState>();
    private readonly HashSet<Collider> targetColliders = new HashSet<Collider>();
    private readonly List<GameObject> fixtures = new List<GameObject>();
    private readonly Dictionary<string, GameObject> lowHeightFixtures = new Dictionary<string, GameObject>();
    private GameObject lowHeightGround;
    private readonly CaseMetrics[] caseMetrics = new CaseMetrics[4];
    private StreamWriter csvWriter;
    private string reportPath;
    private string sceneName;
    private int currentCaseIndex;
    private int caseSampleCount;
    private int totalSampleCount;
    private float runStartedAt;
    private float nextSampleRealtime;
    private bool running;
    private bool cleanedUp;
#if UNITY_EDITOR
    private readonly List<SceneDirtyState> initialSceneDirtyStates = new List<SceneDirtyState>();
#endif

    private void Start()
    {
        if (InitializeRun(true))
            running = true;
    }

    public void RunAllCasesNow()
    {
        if (Application.isPlaying)
        {
            Debug.LogError("ECHO VISION VALIDATION | RunAllCasesNow is edit-mode only; Play mode auto-run remains active.");
            return;
        }

        if (!InitializeRun(false))
            return;

        try
        {
            for (currentCaseIndex = 0; currentCaseIndex < CaseNames.Length; currentCaseIndex++)
            {
                caseSampleCount = 0;
                ActivateCase(currentCaseIndex);
                ScanSensorSynchronously();

                for (int sample = 0; sample < SamplesPerCase; sample++)
                {
                    ScanSensorSynchronously();
                    RecordSample();
                    caseSampleCount++;
                }

                if (CaseNames[currentCaseIndex] == "ground_only" || CaseNames[currentCaseIndex] == "no_target")
                    LogFixturePerception(CaseNames[currentCaseIndex]);
            }

            RunLowHeightFixtures();
            FinishRun(true);
        }
        catch (Exception exception)
        {
            running = false;
            CloseCsv();
            RestoreAndDestroyFixtures(true);
            Debug.LogException(exception);
        }
    }

    private bool InitializeRun(bool automaticPlayRun)
    {
        ResetRunState();
        if (rangeSensor == null)
            rangeSensor = GetComponent<ECHO_VISION_RangeSensor>();
        if (rangeSensor == null)
        {
            Debug.LogError("ECHO VISION VALIDATION | RangeSensor missing on runner GameObject.");
            if (automaticPlayRun)
                enabled = false;
            return false;
        }

        maxDistance = rangeSensor.MaxDistance;
        sampleRate = rangeSensor.SampleRate;
        detectionLayers = rangeSensor.DetectionLayers;
        horizontalSpread = rangeSensor.HorizontalSpread;
        verticalSpread = rangeSensor.VerticalSpread;
        obstacleRayCount = rangeSensor.ObstacleRayCount;
        distanceNoiseAmplitude = rangeSensor.DistanceNoiseAmplitude;
        rangeSensor.ResetDistanceNoiseSequence();

        if (obstacleRayCount != 7 || sampleRate != 20f || maxDistance <= 0f || detectionLayers.value == 0 ||
            horizontalSpread <= 0f || verticalSpread <= 0f)
        {
            Debug.LogError("ECHO VISION VALIDATION | Mirror must match current 7-ray cone, 20 Hz sensor settings.");
            if (automaticPlayRun)
                enabled = false;
            return false;
        }

#if UNITY_EDITOR
        if (!automaticPlayRun)
            CaptureSceneDirtyStates();
#endif
        sceneName = SceneManager.GetActiveScene().name;
        groundPlaneY = transform.position.y - 1.47f;
        supportGroundCollider = null;
        if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit groundHit,
                maxDistance * 2f, detectionLayers, QueryTriggerInteraction.Ignore))
        {
            groundPlaneY = groundHit.point.y;
            if (groundHit.normal.y >= ObstacleNormalYThreshold && !(groundHit.collider is CharacterController))
                supportGroundCollider = groundHit.collider;
        }

        DisableOriginalColliders();
        CreateFixtures();
        OpenCsv();

        currentCaseIndex = 0;
        caseSampleCount = 0;
        ActivateCase(currentCaseIndex);
        runStartedAt = Time.realtimeSinceStartup;
        if (automaticPlayRun)
        {
            // Let the sensor's Update perform a fresh scan after fixture activation.
            nextSampleRealtime = runStartedAt + (1f / sampleRate) + 0.01f;
        }
        running = automaticPlayRun;

        Debug.Log(
            $"ECHO VISION VALIDATION | Started | Scene: {sceneName} | Cases: {string.Join(", ", CaseNames)} | " +
            $"Samples/case: {SamplesPerCase} | Sensor geometry: {obstacleRayCount} obstacle + 3 ground rays | " +
            $"Deterministic distance noise amplitude: {distanceNoiseAmplitude:F3} m");
        return true;
    }

    private void ScanSensorSynchronously()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        MethodInfo scanEnvironment = typeof(ECHO_VISION_RangeSensor).GetMethod("ScanEnvironment", flags);
        MethodInfo scanGround = typeof(ECHO_VISION_RangeSensor).GetMethod("ScanGround", flags);
        if (scanEnvironment == null || scanGround == null)
            throw new MissingMethodException("ECHO_VISION_RangeSensor scan methods were not found.");

        scanEnvironment.Invoke(rangeSensor, null);
        scanGround.Invoke(rangeSensor, null);
    }

#if UNITY_EDITOR
    private void CaptureSceneDirtyStates()
    {
        initialSceneDirtyStates.Clear();
        for (int i = 0; i < SceneManager.sceneCount; i++)
        {
            Scene scene = SceneManager.GetSceneAt(i);
            initialSceneDirtyStates.Add(new SceneDirtyState(scene, scene.isDirty));
        }
    }
#endif

    private void ResetRunState()
    {
        CloseCsv();
        running = false;
        cleanedUp = false;
        currentCaseIndex = 0;
        caseSampleCount = 0;
        totalSampleCount = 0;
        originalColliders.Clear();
        targetColliders.Clear();
        fixtures.Clear();
        lowHeightFixtures.Clear();
        lowHeightGround = null;
        supportGroundCollider = null;

        for (int i = 0; i < caseMetrics.Length; i++)
            caseMetrics[i] = new CaseMetrics();
    }

    private void LateUpdate()
    {
        if (!running || Time.realtimeSinceStartup < nextSampleRealtime)
            return;

        RecordSample();
        caseSampleCount++;

        if (caseSampleCount >= SamplesPerCase)
        {
            currentCaseIndex++;
            caseSampleCount = 0;
            if (currentCaseIndex >= CaseNames.Length)
            {
                FinishRun(false);
                return;
            }

            ActivateCase(currentCaseIndex);
            // Transition occurs after RangeSensor.Update; wait one full sensor period before sampling.
            nextSampleRealtime = Time.realtimeSinceStartup + (1f / sampleRate) + 0.01f;
            return;
        }

        nextSampleRealtime += 1f / sampleRate;
        if (nextSampleRealtime < Time.realtimeSinceStartup)
            nextSampleRealtime = Time.realtimeSinceStartup + 1f / sampleRate;
    }

    private void DisableOriginalColliders()
    {
        Collider[] colliders = FindObjectsByType<Collider>(FindObjectsInactive.Include);
        foreach (Collider collider in colliders)
        {
            if (collider == null)
                continue;

            // StarterAssets.FirstPersonController.Update calls CharacterController.Move every frame.
            if (collider is CharacterController || collider == supportGroundCollider)
                continue;

            originalColliders.Add(new ColliderState(collider, collider.enabled));
            collider.enabled = false;
        }

        Physics.SyncTransforms();
    }

    private void CreateFixtures()
    {
        int fixtureLayer = FindFirstIncludedLayer();
        GameObject centered = CreateBoxFixture("ECHO_VALIDATION_CenteredObstacle",
            transform.position + transform.forward * ObstacleForwardOffset,
            new Vector3(0.8f, 1.2f, 0.3f), fixtureLayer);
        targetColliders.Add(centered.GetComponent<Collider>());

        Vector3 offsetDirection = Quaternion.Euler(0f, 15f, 0f) * transform.forward;
        GameObject offset = CreateBoxFixture("ECHO_VALIDATION_OffsetObstacle",
            transform.position + offsetDirection * ObstacleForwardOffset,
            new Vector3(0.8f, 1.2f, 0.3f), fixtureLayer);
        targetColliders.Add(offset.GetComponent<Collider>());

        Vector3 groundCenter = transform.position + transform.forward * 2f - Vector3.up * 1.2f;
        GameObject ground = CreateBoxFixture("ECHO_VALIDATION_GroundSurface",
            groundCenter, new Vector3(4f, 0.2f, 4f), fixtureLayer);
        // Ground collider is intentionally excluded from obstacle ground truth.

        Vector3 lowGroundCenter = transform.position + transform.forward * 2.2f;
        lowGroundCenter.y = groundPlaneY - 0.1f;
        lowHeightGround = CreateBoxFixture("ECHO_VALIDATION_LowHeightGround",
            lowGroundCenter, new Vector3(6f, 0.2f, 6f), fixtureLayer);
        AddLowHeightObstacle("ankle_height", "ECHO_VALIDATION_AnkleHeight", 0.45f, fixtureLayer);
        AddLowHeightObstacle("knee_height", "ECHO_VALIDATION_KneeHeight", 0.65f, fixtureLayer);
        AddLowHeightObstacle("hip_height", "ECHO_VALIDATION_HipHeight", 0.95f, fixtureLayer);
        AddLowHeightObstacle("normal_height", "ECHO_VALIDATION_NormalHeight", 1.4f, fixtureLayer);

        centered.SetActive(false);
        offset.SetActive(false);
        ground.SetActive(false);
        lowHeightGround.SetActive(false);
        foreach (GameObject fixture in lowHeightFixtures.Values)
            fixture.SetActive(false);
    }

    private void AddLowHeightObstacle(string caseName, string objectName, float height, int layer)
    {
        Vector3 center = transform.position + transform.forward * ObstacleForwardOffset;
        center.y = groundPlaneY + height * 0.5f;
        GameObject fixture = CreateBoxFixture(objectName, center, new Vector3(0.24f, height, 0.3f), layer);
        lowHeightFixtures.Add(caseName, fixture);
    }

    private int FindFirstIncludedLayer()
    {
        for (int layer = 0; layer < 32; layer++)
        {
            if ((detectionLayers.value & (1 << layer)) != 0)
                return layer;
        }

        Debug.LogError("ECHO VISION VALIDATION | Sensor detection layer mask includes no layers.");
        return 0;
    }

    private GameObject CreateBoxFixture(string objectName, Vector3 position, Vector3 size, int layer)
    {
        GameObject fixture = new GameObject(objectName);
        fixture.layer = layer;
        fixture.transform.SetPositionAndRotation(position, Quaternion.identity);
        BoxCollider collider = fixture.AddComponent<BoxCollider>();
        collider.size = size;
        fixtures.Add(fixture);
        return fixture;
    }

    private void ActivateCase(int caseIndex)
    {
        foreach (GameObject fixture in fixtures)
        {
            if (fixture != null)
                fixture.SetActive(false);
        }

        targetColliders.Clear();
        string caseName = CaseNames[caseIndex];
        if (caseName == "centered_obstacle")
        {
            SetFixtureActive("ECHO_VALIDATION_CenteredObstacle", true, true);
        }
        else if (caseName == "offset_obstacle")
        {
            SetFixtureActive("ECHO_VALIDATION_OffsetObstacle", true, true);
        }
        else if (caseName == "ground_only")
        {
            SetFixtureActive("ECHO_VALIDATION_GroundSurface", true, false);
        }

        Physics.SyncTransforms();
        Debug.Log($"ECHO VISION VALIDATION | CASE | {caseName} | sample preparation");
    }

    private void SetFixtureActive(string fixtureName, bool active, bool isObstacle)
    {
        foreach (GameObject fixture in fixtures)
        {
            if (fixture == null || fixture.name != fixtureName)
                continue;

            fixture.SetActive(active);
            if (isObstacle)
            {
                Collider collider = fixture.GetComponent<Collider>();
                if (collider != null)
                    targetColliders.Add(collider);
            }
            return;
        }
    }

    private void RecordSample()
    {
        float groundTruthDistance = GetGroundTruthDistance(out string groundTruthObject);
        float sensorDistance = rangeSensor.CurrentDistance;
        string sensorObject = string.IsNullOrEmpty(rangeSensor.CurrentObject) ? "None" : rangeSensor.CurrentObject;
        bool hasGroundTruth = groundTruthDistance >= 0f;
        bool sensorDetected = sensorDistance >= 0f;
        bool missed = hasGroundTruth && !sensorDetected;
        float absoluteError = hasGroundTruth && sensorDetected
            ? Mathf.Abs(sensorDistance - groundTruthDistance)
            : -1f;

        CaseMetrics metrics = caseMetrics[currentCaseIndex];
        metrics.samples++;
        if (hasGroundTruth)
        {
            metrics.groundTruthPositives++;
            if (missed)
                metrics.misses++;
            else if (sensorDetected)
            {
                metrics.matches++;
                metrics.absoluteErrorSum += absoluteError;
            }
        }

        totalSampleCount++;
        WriteCsvRow(CaseNames[currentCaseIndex], caseSampleCount + 1, sensorObject, sensorDistance,
            groundTruthObject, groundTruthDistance, absoluteError, missed,
            rangeSensor.GroundDetected, rangeSensor.GroundDistance);
    }

    private void RunLowHeightFixtures()
    {
        foreach (GameObject fixture in fixtures)
        {
            if (fixture != null)
                fixture.SetActive(false);
        }
        targetColliders.Clear();

        lowHeightGround.SetActive(true);
        Physics.SyncTransforms();
        ScanSensorSynchronously();

        foreach (KeyValuePair<string, GameObject> fixtureCase in lowHeightFixtures)
        {
            foreach (GameObject fixture in fixtures)
            {
                if (fixture != null)
                    fixture.SetActive(false);
            }

            lowHeightGround.SetActive(true);
            GameObject target = fixtureCase.Value;
            target.SetActive(true);
            targetColliders.Clear();
            targetColliders.Add(target.GetComponent<Collider>());
            Physics.SyncTransforms();
            ScanSensorSynchronously();

            bool detected = false;
            ECHO_VISION_RangeSensor.ObstacleDetection detection = default;
            foreach (ECHO_VISION_RangeSensor.ObstacleDetection candidate in rangeSensor.ObstacleDetections)
            {
                if (candidate.Target != target)
                    continue;

                detected = true;
                detection = candidate;
                break;
            }

            Camera sensorCamera = GetComponent<Camera>();
            Bounds bounds = target.GetComponent<Collider>().bounds;
            Vector3 viewport = sensorCamera != null
                ? sensorCamera.WorldToViewportPoint(bounds.center)
                : Vector3.zero;
            bool cameraFramed = sensorCamera != null && viewport.z > 0f &&
                                viewport.x >= 0f && viewport.x <= 1f &&
                                viewport.y >= 0f && viewport.y <= 1f;

            string detectionResult = detected
                ? $"Detected | {detection.Distance:F2} m | {detection.Angle:+0.0;-0.0;0.0}°"
                : "Missed | Distance: N/A | Angle: N/A";
            Debug.Log($"ECHO VISION | LOW HEIGHT TEST | {fixtureCase.Key} | {detectionResult} | " +
                      $"FreeSpace: {(rangeSensor.FreeSpaceClear ? "Clear" : "Blocked")} | " +
                      $"Ground: {(rangeSensor.GroundDetected ? "Detected" : "NotDetected")} | " +
                      $"Traversable: {(rangeSensor.GroundTraversable ? "Yes" : "No")} | " +
                      $"Camera: {(cameraFramed ? "Framed" : "Clipped")}");
        }

        foreach (GameObject fixture in fixtures)
        {
            if (fixture != null)
                fixture.SetActive(false);
        }
        targetColliders.Clear();
        lowHeightGround.SetActive(true);
        Physics.SyncTransforms();
        ScanSensorSynchronously();
        LogFixturePerception("ground_only_low_height_suite");

        lowHeightGround.SetActive(false);
        Physics.SyncTransforms();
        ScanSensorSynchronously();
        LogFixturePerception("no_target_low_height_suite");
    }

    private void LogFixturePerception(string caseName)
    {
        Debug.Log($"ECHO VISION | FIXTURE STATE | {caseName} | " +
                  $"FreeSpace: {(rangeSensor.FreeSpaceClear ? "Clear" : "Blocked")} | " +
                  $"Ground: {(rangeSensor.GroundDetected ? "Detected" : "NotDetected")} | " +
                  $"Traversable: {(rangeSensor.GroundTraversable ? "Yes" : "No")}");
    }

    private float GetGroundTruthDistance(out string detectedObject)
    {
        detectedObject = string.Empty;
        float nearestDistance = maxDistance;
        for (int rayIndex = 0; rayIndex < obstacleRayCount; rayIndex++)
        {
            Vector3 direction;
            if (rayIndex == 0)
            {
                direction = transform.forward;
            }
            else
            {
                float angle = (rayIndex - 1) * 60f * Mathf.Deg2Rad;
                float horizontalAngle = Mathf.Cos(angle) * horizontalSpread;
                float verticalAngle = Mathf.Sin(angle) * verticalSpread;
                direction = (Quaternion.Euler(-verticalAngle, horizontalAngle, 0f) * transform.forward).normalized;
            }

            foreach (Collider target in targetColliders)
            {
                if (target == null || !target.enabled || !target.gameObject.activeInHierarchy ||
                    (detectionLayers.value & (1 << target.gameObject.layer)) == 0)
                    continue;

                if (!IntersectAabb(transform.position, direction, target.bounds,
                        maxDistance, out float hitDistance, out Vector3 hitNormal) ||
                    hitNormal.y >= ObstacleNormalYThreshold || hitDistance >= nearestDistance)
                    continue;

                nearestDistance = hitDistance;
                detectedObject = target.gameObject.name;
            }
        }

        return detectedObject.Length == 0 ? -1f : nearestDistance;
    }

    private static bool IntersectAabb(Vector3 origin, Vector3 direction, Bounds bounds,
        float maxRange, out float distance, out Vector3 entryNormal)
    {
        distance = 0f;
        entryNormal = Vector3.zero;
        float near = 0f;
        float far = maxRange;

        if (!ClipAxis(origin.x, direction.x, bounds.min.x, bounds.max.x,
                Vector3.left, Vector3.right, ref near, ref far, ref entryNormal) ||
            !ClipAxis(origin.y, direction.y, bounds.min.y, bounds.max.y,
                Vector3.down, Vector3.up, ref near, ref far, ref entryNormal) ||
            !ClipAxis(origin.z, direction.z, bounds.min.z, bounds.max.z,
                Vector3.back, Vector3.forward, ref near, ref far, ref entryNormal))
            return false;

        if (far < 0f || near > maxRange)
            return false;

        distance = near;
        return distance >= 0f && distance <= maxRange;
    }

    private static bool ClipAxis(float origin, float direction, float min, float max,
        Vector3 negativeFaceNormal, Vector3 positiveFaceNormal,
        ref float near, ref float far, ref Vector3 entryNormal)
    {
        if (Mathf.Abs(direction) < 0.000001f)
            return origin >= min && origin <= max;

        float first = (min - origin) / direction;
        float second = (max - origin) / direction;
        Vector3 firstNormal = negativeFaceNormal;
        if (first > second)
        {
            float swap = first;
            first = second;
            second = swap;
            firstNormal = positiveFaceNormal;
        }

        if (first > near)
        {
            near = first;
            entryNormal = firstNormal;
        }

        far = Mathf.Min(far, second);
        return near <= far;
    }

    private void OpenCsv()
    {
        reportPath = Path.Combine(Application.persistentDataPath,
            $"ECHO_VISION_validation_cases_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.csv");
        try
        {
            csvWriter = new StreamWriter(reportPath, false, new UTF8Encoding(false));
            csvWriter.WriteLine("sample,case,case_sample,elapsed_s,scene,sensor_object,sensor_distance_m,ground_truth_object,ground_truth_distance_m,absolute_error_m,missed,ground_detected,ground_distance_m,ray_pattern,horizontal_spread_deg,vertical_spread_deg,max_range_m,sample_rate_hz");
            csvWriter.Flush();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"ECHO VISION VALIDATION | CSV unavailable: {exception.Message}");
            reportPath = "unavailable";
        }
    }

    private void WriteCsvRow(string caseName, int caseSample, string sensorObject, float sensorDistance,
        string groundTruthObject, float groundTruthDistance, float absoluteError, bool missed,
        bool groundDetected, float groundDistance)
    {
        if (csvWriter == null)
            return;

        csvWriter.WriteLine(string.Join(",",
            totalSampleCount.ToString(CultureInfo.InvariantCulture), Csv(caseName),
            caseSample.ToString(CultureInfo.InvariantCulture),
            Format(Time.realtimeSinceStartup - runStartedAt), Csv(sceneName), Csv(sensorObject),
            NullableFormat(sensorDistance), Csv(groundTruthObject), NullableFormat(groundTruthDistance),
            NullableFormat(absoluteError), missed ? "true" : "false",
            groundDetected ? "true" : "false", NullableFormat(groundDistance),
            "7_obstacle+3_ground", Format(horizontalSpread), Format(verticalSpread),
            Format(maxDistance), Format(sampleRate)));
        csvWriter.Flush();
    }

    private void FinishRun(bool immediateCleanup)
    {
        running = false;
        CloseCsv();
        RestoreAndDestroyFixtures(immediateCleanup);

        Debug.Log("ECHO VISION VALIDATION | CASE SUMMARIES");
        for (int i = 0; i < caseMetrics.Length; i++)
            LogSummary(CaseNames[i], caseMetrics[i]);

        CaseMetrics overall = new CaseMetrics();
        foreach (CaseMetrics metrics in caseMetrics)
        {
            overall.samples += metrics.samples;
            overall.groundTruthPositives += metrics.groundTruthPositives;
            overall.matches += metrics.matches;
            overall.misses += metrics.misses;
            overall.absoluteErrorSum += metrics.absoluteErrorSum;
        }

        LogSummary("OVERALL", overall);
        Debug.Log($"ECHO VISION VALIDATION | CSV: {reportPath} | Total samples: {totalSampleCount}");
    }

    private void LogSummary(string label, CaseMetrics metrics)
    {
        string meanError = metrics.matches > 0
            ? $"{metrics.absoluteErrorSum / metrics.matches:F3} m ({metrics.matches} matched samples)"
            : "N/A (0 matched samples)";
        string missRate = metrics.groundTruthPositives > 0
            ? $"{(double)metrics.misses / metrics.groundTruthPositives:P1} " +
              $"({metrics.misses}/{metrics.groundTruthPositives} GT-positive samples)"
            : "N/A (0 GT-positive samples)";

        Debug.Log($"ECHO VISION VALIDATION | SUMMARY | {label} | Samples: {metrics.samples} | " +
                  $"GT-positive: {metrics.groundTruthPositives} | Matched: {metrics.matches} | " +
                  $"Misses: {metrics.misses} | MAE: {meanError} | Miss rate: {missRate}");
    }

    private void OnDisable()
    {
        running = false;
        CloseCsv();
        RestoreAndDestroyFixtures(false);
    }

    private void OnDestroy()
    {
        running = false;
        CloseCsv();
        RestoreAndDestroyFixtures(false);
    }

    private void RestoreAndDestroyFixtures(bool immediate)
    {
        if (cleanedUp)
            return;
        cleanedUp = true;

        foreach (GameObject fixture in fixtures)
        {
            if (fixture != null)
            {
                if (immediate)
                    DestroyImmediate(fixture);
                else
                    Destroy(fixture);
            }
        }

        foreach (ColliderState state in originalColliders)
        {
            if (state.Collider != null)
                state.Collider.enabled = state.WasEnabled;
        }

        Physics.SyncTransforms();
#if UNITY_EDITOR
        foreach (SceneDirtyState state in initialSceneDirtyStates)
        {
            if (!state.WasDirty && state.Scene.IsValid() && state.Scene.isLoaded)
            {
                if (!EditorSceneManager.SaveScene(state.Scene))
                    Debug.LogWarning($"ECHO VISION VALIDATION | Could not preserve clean scene state: {state.Scene.name}");
            }
        }
        initialSceneDirtyStates.Clear();
#endif
    }

    private void CloseCsv()
    {
        if (csvWriter == null)
            return;

        csvWriter.Dispose();
        csvWriter = null;
    }

    private static string NullableFormat(float value)
    {
        return value >= 0f ? Format(value) : string.Empty;
    }

    private static string Format(float value)
    {
        return value.ToString("F3", CultureInfo.InvariantCulture);
    }

    private static string Csv(string value)
    {
        return $"\"{(value ?? string.Empty).Replace("\"", "\"\"")}\"";
    }

    private sealed class CaseMetrics
    {
        public int samples;
        public int groundTruthPositives;
        public int matches;
        public int misses;
        public double absoluteErrorSum;
    }

    private readonly struct ColliderState
    {
        public readonly Collider Collider;
        public readonly bool WasEnabled;

        public ColliderState(Collider collider, bool wasEnabled)
        {
            Collider = collider;
            WasEnabled = wasEnabled;
        }
    }

#if UNITY_EDITOR
    private readonly struct SceneDirtyState
    {
        public readonly Scene Scene;
        public readonly bool WasDirty;

        public SceneDirtyState(Scene scene, bool wasDirty)
        {
            Scene = scene;
            WasDirty = wasDirty;
        }
    }
#endif
}
