using System;
using System.Text;
using Unity.Profiling;
using UnityEngine;

public class ScoreBugPerfLogger : IDisposable
{
    private ProfilerRecorder m_CpuMainThreadRecorder;
    private ProfilerRecorder m_CpuRenderThreadRecorder;
    private ProfilerRecorder m_GpuFrameRecorder;

    private float m_AccumulatedMainCpuMs;
    private float m_AccumulatedRenderCpuMs;
    private float m_AccumulatedGpuMs;
    private int m_SampleCount;

    private float m_WorstFrameMainCpuMs;

    public void Initialize()
    {
        // Start lightweight recorders using correct Unity 6 ProfilerCategory enums
        m_CpuMainThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");
        m_CpuRenderThreadRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Render Thread");
        m_GpuFrameRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Render, "GPU Frame Time");
    }

    /// <summary>
    /// Call this every frame inside your Update or LateUpdate loop to capture current frame data.
    /// </summary>
    public void SampleFrame()
    {
        if (!m_CpuMainThreadRecorder.Valid) return;

        // ProfilerRecorder values are returned in nanoseconds; convert to milliseconds
        float mainCpuMs = m_CpuMainThreadRecorder.LastValue * 1e-6f;
        float renderCpuMs = m_CpuRenderThreadRecorder.Valid ? m_CpuRenderThreadRecorder.LastValue * 1e-6f : 0f;
        float gpuMs = m_GpuFrameRecorder.Valid ? m_GpuFrameRecorder.LastValue * 1e-6f : 0f;

        m_AccumulatedMainCpuMs += mainCpuMs;
        m_AccumulatedRenderCpuMs += renderCpuMs;
        m_AccumulatedGpuMs += gpuMs;
        m_SampleCount++;

        if (mainCpuMs > m_WorstFrameMainCpuMs)
        {
            m_WorstFrameMainCpuMs = mainCpuMs;
        }
    }

    /// <summary>
    /// Call this when your logging interval triggers (e.g., every 10 seconds).
    /// Resets accumulators for the next window.
    /// </summary>
    public string FlushReport(float intervalSeconds, int totalFrames)
    {
        if (m_SampleCount == 0) return "No performance samples recorded.";

        float avgMainCpu = m_AccumulatedMainCpuMs / m_SampleCount;
        float avgRenderCpu = m_AccumulatedRenderCpuMs / m_SampleCount;
        float avgGpu = m_AccumulatedGpuMs / m_SampleCount;
        float worstFrame = m_WorstFrameMainCpuMs;

        // Reset tracking for the next interval
        m_AccumulatedMainCpuMs = 0f;
        m_AccumulatedRenderCpuMs = 0f;
        m_AccumulatedGpuMs = 0f;
        m_WorstFrameMainCpuMs = 0f;
        m_SampleCount = 0;

        return $"SCOREBUG perf: {intervalSeconds:F1} s, {totalFrames} frames, " +
               $"CPU Main avg: {avgMainCpu:F1}ms (Render: {avgRenderCpu:F1}ms) | " +
               $"GPU avg: {avgGpu:F1}ms | Worst Frame CPU: {worstFrame:F1} ms";
    }

    public void Dispose()
    {
        if (m_CpuMainThreadRecorder.Valid)
            m_CpuMainThreadRecorder.Dispose();

        if (m_CpuRenderThreadRecorder.Valid)
            m_CpuRenderThreadRecorder.Dispose();

        if (m_GpuFrameRecorder.Valid)
            m_GpuFrameRecorder.Dispose();
    }
}