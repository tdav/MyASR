using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MyASR.Asr;

/// <summary>ONNX Runtime implementation of <see cref="IRnnTNetwork"/>: three sessions (encoder, decoder, joint).</summary>
public sealed class OnnxRnnTNetwork : IRnnTNetwork
{
    private const int PredHidden = 320;

    private readonly InferenceSession encoder;
    private readonly InferenceSession decoder;
    private readonly InferenceSession joint;

    public OnnxRnnTNetwork(string encoderPath, string decoderPath, string jointPath, int blankIndex)
    {
        var opts = new SessionOptions
        {
            ExecutionMode = ExecutionMode.ORT_PARALLEL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            InterOpNumThreads = 1,
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2)
        };
        encoder = new InferenceSession(encoderPath, opts);
        decoder = new InferenceSession(decoderPath, opts);
        joint = new InferenceSession(jointPath, opts);
        BlankIndex = blankIndex;
    }

    public int BlankIndex { get; }

    public int EncoderFrames(float[,] mel, out float[][] frames)
    {
        // Encoder: input [1, n_mels=64, T] -> encoder output [1, d_model=768, T/4].
        var T = mel.GetLength(0);
        var M = mel.GetLength(1);
        var inputData = new float[1 * M * T];
        for (var t = 0; t < T; t++)
            for (var m = 0; m < M; m++)
                inputData[m * T + t] = mel[t, m]; // row-major: [1, M, T]

        var input = new DenseTensor<float>(inputData, new[] { 1, M, T });
        var lengths = new DenseTensor<long>(new long[] { T }, new[] { 1 });

        var inputNames = encoder.InputMetadata.Keys.ToArray();
        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor(inputNames[0], input),
            NamedOnnxValue.CreateFromTensor(inputNames[1], lengths)
        };
        using var results = encoder.Run(inputs);
        var outArr = results.ToArray();
        var firstOut = outArr[0].AsTensor<float>(); // [1, 768, T/4]
        var dims = firstOut.Dimensions.ToArray();
        var arr = firstOut.ToArray();
        var outT = dims[2];
        var outD = dims[1];
        var encodedLen = outArr[1].AsTensor<int>()[0]; // actual valid frames
        var count = Math.Min(encodedLen, outT);

        frames = new float[count][];
        for (var t = 0; t < count; t++)
        {
            var frame = new float[outD];
            for (var d = 0; d < outD; d++) frame[d] = arr[d * outT + t];
            frames[t] = frame;
        }
        return count;
    }

    public RnnTState InitialState() => new(new float[PredHidden], new float[PredHidden]);

    public (float[] pred, RnnTState next) Predict(int token, RnnTState state)
    {
        // Decoder inputs: x [1,1], h.1 [1,1,320], c.1 [1,1,320]
        var input = new DenseTensor<long>(new long[] { token }, new[] { 1, 1 });
        var h = new DenseTensor<float>(state.H.ToArray(), new[] { 1, 1, PredHidden });
        var c = new DenseTensor<float>(state.C.ToArray(), new[] { 1, 1, PredHidden });
        var inputNames = decoder.InputMetadata.Keys.ToArray();
        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor(inputNames[0], input),
            NamedOnnxValue.CreateFromTensor(inputNames[1], h),
            NamedOnnxValue.CreateFromTensor(inputNames[2], c)
        };
        using var results = decoder.Run(inputs);
        var arr = results.ToArray();
        // dec output: [1,1,320] - feeds the joint network as [1,320,1]
        var rawDec = arr[0].AsTensor<float>().ToArray();
        var pred = new float[PredHidden];
        Array.Copy(rawDec, pred, PredHidden);
        var next = new RnnTState(arr[1].AsTensor<float>().ToArray(), arr[2].AsTensor<float>().ToArray());
        return (pred, next);
    }

    public float[] Joint(float[] encFrame, float[] pred)
    {
        // enc: [1,768,1], dec: [1,320,1]
        var enc = new DenseTensor<float>(encFrame, new[] { 1, encFrame.Length, 1 });
        var predT = new DenseTensor<float>(pred, new[] { 1, PredHidden, 1 });
        var inputNames = joint.InputMetadata.Keys.ToArray();
        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor(inputNames[0], enc),
            NamedOnnxValue.CreateFromTensor(inputNames[1], predT)
        };
        using var results = joint.Run(inputs);
        return results.First().AsTensor<float>().ToArray();
    }

    public void Dispose()
    {
        encoder.Dispose();
        decoder.Dispose();
        joint.Dispose();
    }
}
