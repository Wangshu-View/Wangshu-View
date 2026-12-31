using System.Diagnostics;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

if (args.Length != 1)
    throw new ArgumentException("Usage: OnnxProbe <DocRes export folder>");

var folder = Path.GetFullPath(args[0]);
const int Side = 128;
const int Threads = 4;
long[] inputShape = [1, 6, Side, Side];
long[] outputShape = [1, 3, Side, Side];
var input = ReadTensor(Path.Combine(folder, "input.f32"), 6 * Side * Side);
var expected = ReadTensor(Path.Combine(folder, "pytorch-output.f32"), 3 * Side * Side);
using var options = new SessionOptions
{
    IntraOpNumThreads = Threads,
    InterOpNumThreads = 1,
    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
};
var timer = Stopwatch.StartNew();
using var session = new InferenceSession(Path.Combine(folder, "docres-128-fp32.onnx"), options);
var modelLoadMs = timer.Elapsed.TotalMilliseconds;
using var inputValue = OrtValue.CreateTensorValueFromMemory(input, inputShape);
using var run = new RunOptions();
var inferenceMs = new List<double>();
var maxDifference = 0.0;
var totalDifference = 0.0;

for (var trial = 0; trial < 4; trial++)
{
    timer.Restart();
    using var results = session.Run(run, ["image_and_prompt"], [inputValue], ["restored"]);
    inferenceMs.Add(timer.Elapsed.TotalMilliseconds);
    var result = results[0];
    var shape = result.GetTensorTypeAndShape().Shape;
    if (!shape.SequenceEqual(outputShape))
        throw new InvalidDataException("Unexpected DocRes output shape");

    var actual = result.GetTensorDataAsSpan<float>();
    for (var i = 0; i < actual.Length; i++)
    {
        if (!float.IsFinite(actual[i]))
            throw new InvalidDataException("DocRes returned a non-finite value");
        var difference = Math.Abs((double)actual[i] - expected[i]);
        maxDifference = Math.Max(maxDifference, difference);
        totalDifference += difference;
    }
}

if (maxDifference > 0.001)
    throw new InvalidDataException($"DocRes does not match the reference tensor. Max error: {maxDifference}");

using var process = Process.GetCurrentProcess();
var report = new
{
    device = "Windows x64 CPU",
    inputShape,
    outputShape,
    threads = Threads,
    modelLoadMs,
    inferenceMs,
    maxDifference,
    meanDifference = totalDifference / (inferenceMs.Count * expected.Length),
    peakWorkingSetMiB = process.PeakWorkingSet64 / 1048576.0,
    note = "Model and tensor output comparison. Timings exclude input preparation, image reconstruction and encoding."
};
var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
File.WriteAllText(Path.Combine(folder, "csharp-cpu.json"), json);
Console.WriteLine(json);

static float[] ReadTensor(string path, int elements)
{
    var bytes = File.ReadAllBytes(path);
    if (bytes.Length != elements * sizeof(float))
        throw new InvalidDataException($"Unexpected tensor length: {path}");
    var tensor = new float[elements];
    Buffer.BlockCopy(bytes, 0, tensor, 0, bytes.Length);
    if (tensor.Any(value => !float.IsFinite(value)))
        throw new InvalidDataException($"Invalid tensor value: {path}");
    return tensor;
}
