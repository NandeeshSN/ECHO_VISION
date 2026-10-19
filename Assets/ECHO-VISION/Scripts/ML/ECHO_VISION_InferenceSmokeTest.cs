using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Unity.InferenceEngine;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class ECHO_VISION_InferenceSmokeTest : MonoBehaviour
{
    private const string ModelResourcePath = "YOLO11n_256";
    private static readonly string ResultPath = Path.Combine(Application.dataPath, "..", "Logs", "ECHO_SMOKE_RESULT.txt");
    private const int InputSize = ECHO_VISION_YoloDecoder.InputSize;
    private const int NumClasses = ECHO_VISION_YoloDecoder.NumClasses;
    private const int NumAnchors = ECHO_VISION_YoloDecoder.NumAnchors;
    private const float ConfidenceThreshold = ECHO_VISION_YoloDecoder.DefaultConfidenceThreshold;
    private const float IouThreshold = ECHO_VISION_YoloDecoder.DefaultIouThreshold;
    private const float StartDelay = 1f;
    private const float Timeout = 15f;

    private bool finished;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoRun()
    {
        var runner = new GameObject("ECHO_VISION_InferenceSmokeTest");
        runner.AddComponent<ECHO_VISION_InferenceSmokeTest>();
    }

    private void Update()
    {
        if (finished)
            return;

        var sensor = FindAnyObjectByType<ECHO_VISION_RangeSensor>();
        if (sensor == null)
        {
            if (Time.time > Timeout)
            {
                finished = true;
                Emit("ECHO_SMOKE_ERROR RangeSensor not found in scene.", true);
            }
            return;
        }

        if (Time.time < StartDelay || sensor.FrameId <= 0)
        {
            if (Time.time > Timeout)
            {
                finished = true;
                Emit($"ECHO_SMOKE_ERROR No camera frame captured. FrameId={sensor.FrameId}.", true);
            }
            return;
        }

        finished = true;
        RunSingleInference(sensor);
    }

    private void RunSingleInference(ECHO_VISION_RangeSensor sensor)
    {
        RenderTexture sRGBFrame = null;
        Worker worker = null;
        try { File.WriteAllText(ResultPath, string.Empty); } catch (Exception) { }
        try
        {
            var modelAsset = Resources.Load<ModelAsset>(ModelResourcePath);
            if (modelAsset == null)
            {
                Emit($"ECHO_SMOKE_ERROR ModelAsset '{ModelResourcePath}' failed to load from Resources.", true);
                return;
            }

            var model = ModelLoader.Load(modelAsset);
            Emit($"ECHO_SMOKE_MODEL name={modelAsset.name} inputs={DescribeInputs(model)} outputs={DescribeOutputs(model)}");

            var captureTime = Stopwatch.StartNew();
            worker = new Worker(model, BackendType.CPU);
            captureTime.Stop();
            Emit($"ECHO_SMOKE_WORKER backend=CPU create_ms={Ms(captureTime.Elapsed.TotalMilliseconds)}");

            var frame = sensor.GetLatestFrame();
            Emit($"ECHO_SMOKE_FRAME frame_id={sensor.FrameId} size={frame.width}x{frame.height} source={frame.name}");

            var preprocess = Stopwatch.StartNew();
            sRGBFrame = RenderTexture.GetTemporary(InputSize, InputSize, 0, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.sRGB);
            Graphics.Blit(frame, sRGBFrame);
            using var input = new Tensor<float>(new TensorShape(1, 3, InputSize, InputSize));
            TextureConverter.ToTensor(sRGBFrame, input);
            preprocess.Stop();

            var inference = Stopwatch.StartNew();
            worker.Schedule(input);
            using var output = worker.PeekOutput().ReadbackAndClone();
            inference.Stop();

            var outputFloat = output as Tensor<float>;
            if (outputFloat == null)
            {
                Emit($"ECHO_SMOKE_ERROR Unexpected output tensor type {output.GetType().Name}.", true);
                return;
            }

            Emit($"ECHO_SMOKE_SHAPES input={input.shape} output={outputFloat.shape}");

            if (outputFloat.shape.rank != 3 || outputFloat.shape[0] != 1 ||
                outputFloat.shape[1] != 4 + NumClasses || outputFloat.shape[2] != NumAnchors)
            {
                Emit($"ECHO_SMOKE_ERROR Unexpected output shape {outputFloat.shape}, expected (1, {4 + NumClasses}, {NumAnchors}).", true);
                return;
            }

            var data = outputFloat.DownloadToArray();
            LogDecodedDetections(data);
            RunNmsSelfCheck();
            Emit($"ECHO_SMOKE_TIME preprocess_ms={Ms(preprocess.Elapsed.TotalMilliseconds)} " +
                      $"inference_ms={Ms(inference.Elapsed.TotalMilliseconds)}");

            worker.Dispose();
        }
        catch (Exception e)
        {
            Debug.LogError($"ECHO_SMOKE_ERROR {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
        }
        finally
        {
            if (sRGBFrame != null)
                RenderTexture.ReleaseTemporary(sRGBFrame);
        }
    }

    private static void LogDecodedDetections(float[] data)
    {
        var detections = ECHO_VISION_YoloDecoder.Decode(data, ConfidenceThreshold, IouThreshold,
            out var candidateCount);

        Emit($"ECHO_SMOKE_DECODE anchors={NumAnchors} confidence_threshold=" +
             $"{ConfidenceThreshold.ToString(CultureInfo.InvariantCulture)} candidate_count={candidateCount} " +
             $"final_count={detections.Count} iou_threshold={IouThreshold.ToString(CultureInfo.InvariantCulture)}");

        if (detections.Count == 0)
            Emit("ECHO_SMOKE_DET none above threshold");
        else
        {
            var top = Math.Min(5, detections.Count);
            for (var i = 0; i < top; i++)
            {
                var d = detections[i];
                Emit($"ECHO_SMOKE_DET{i + 1} class={d.ClassName}({d.ClassId}) " +
                     $"conf={d.Confidence.ToString("F4", CultureInfo.InvariantCulture)} " +
                     $"box_norm=({F4(d.X1)},{F4(d.Y1)},{F4(d.X2)},{F4(d.Y2)}) " +
                     $"box_px=({F1(d.X1 * InputSize)},{F1(d.Y1 * InputSize)},{F1(d.X2 * InputSize)},{F1(d.Y2 * InputSize)})");
            }
        }

        var maxConfidence = FindMaxRawConfidence(data, out var maxClass);
        var maxName = maxClass >= 0 && maxClass < ECHO_VISION_YoloDecoder.CocoNames.Length
            ? ECHO_VISION_YoloDecoder.CocoNames[maxClass]
            : "?";
        Emit($"ECHO_SMOKE_RAW_MAX class={maxName}({maxClass}) conf={F4(maxConfidence)}");
    }

    private static void RunNmsSelfCheck()
    {
        var synthetic = new float[(4 + NumClasses) * NumAnchors];
        SetSyntheticAnchor(synthetic, 0, 0, 0.90f, 128f, 128f, 100f, 100f);
        SetSyntheticAnchor(synthetic, 1, 0, 0.80f, 132f, 128f, 100f, 100f);
        SetSyntheticAnchor(synthetic, 2, 0, 0.70f, 32f, 32f, 20f, 20f);
        SetSyntheticAnchor(synthetic, 3, 5, 0.60f, 128f, 128f, 100f, 100f);

        var kept = ECHO_VISION_YoloDecoder.Decode(synthetic, ConfidenceThreshold, IouThreshold,
            out var candidates);
        var pass = candidates == 4 && kept.Count == 3;

        var keptList = new List<string>(kept.Count);
        foreach (var d in kept)
            keptList.Add($"{d.ClassName}:{d.Confidence.ToString("F2", CultureInfo.InvariantCulture)}");

        Emit($"ECHO_SMOKE_NMS_CHECK candidates={candidates} kept={kept.Count} " +
             $"suppressed={candidates - kept.Count} kept_list={string.Join(",", keptList)} " +
             $"expected=4->3 result={(pass ? "PASS" : "FAIL")}");

        for (var i = 0; i < kept.Count; i++)
        {
            var d = kept[i];
            Emit($"ECHO_SMOKE_NMS_KEPT{i + 1} class={d.ClassName}({d.ClassId}) " +
                 $"conf={F4(d.Confidence)} box_norm=({F4(d.X1)},{F4(d.Y1)},{F4(d.X2)},{F4(d.Y2)}) " +
                 $"box_px=({F1(d.X1 * InputSize)},{F1(d.Y1 * InputSize)},{F1(d.X2 * InputSize)},{F1(d.Y2 * InputSize)})");
        }
    }

    private static void SetSyntheticAnchor(float[] data, int anchor, int classId, float confidence,
        float cx, float cy, float w, float h)
    {
        data[anchor] = cx;
        data[NumAnchors + anchor] = cy;
        data[2 * NumAnchors + anchor] = w;
        data[3 * NumAnchors + anchor] = h;
        data[(4 + classId) * NumAnchors + anchor] = confidence;
    }

    private static float FindMaxRawConfidence(float[] data, out int classId)
    {
        var max = 0f;
        classId = -1;
        for (var c = 0; c < NumClasses; c++)
        {
            var offset = (4 + c) * NumAnchors;
            for (var a = 0; a < NumAnchors; a++)
            {
                var score = data[offset + a];
                if (score > max)
                {
                    max = score;
                    classId = c;
                }
            }
        }
        return max;
    }

    private static string F4(float value)
    {
        return value.ToString("F4", CultureInfo.InvariantCulture);
    }

    private static string F1(float value)
    {
        return value.ToString("F1", CultureInfo.InvariantCulture);
    }

    private static string DescribeInputs(Model model)
    {
        var parts = new List<string>();
        foreach (var input in model.inputs)
            parts.Add($"{input.name}{input.shape}");
        return string.Join(",", parts);
    }

    private static string DescribeOutputs(Model model)
    {
        var parts = new List<string>();
        foreach (var output in model.outputs)
            parts.Add(output.name);
        return string.Join(",", parts);
    }

    private static string Ms(double milliseconds)
    {
        return milliseconds.ToString("F2", CultureInfo.InvariantCulture);
    }

    private static void Emit(string line, bool isError = false)
    {
        if (isError)
            Debug.LogError(line);
        else
            Debug.Log(line);

        try
        {
            File.AppendAllText(ResultPath, line + Environment.NewLine);
        }
        catch (Exception)
        {
        }
    }
}
