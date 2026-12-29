#!/usr/bin/env dotnet
#:project ../src/LibOpus.Interop.Model/LibOpus.Interop.Model.csproj
#:property PublishAot=false

// What libopus's neural features cost on this machine: the time for one 20 ms packet of speech-like audio, as the
// median of many. Run it after eng/build-native.cmake:
//
//   dotnet run -c Release eng/measure-neural.cs
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using LibOpus.Interop;
using LibOpus.Interop.Model;

const int Rate = 48_000;
const int Frame = 960;
const int Packets = 1_500;
float[] speech = Speech(Packets * Frame);
OpusModel model = OpusStandardModel.Shared;

Console.WriteLine($"{RuntimeInformation.RuntimeIdentifier}, {OpusLibrary.Version}");
Console.WriteLine("| 20 ms of mono speech | µs | share of a core |");
Console.WriteLine("| --- | ---: | ---: |");
(byte[][] wide, double encode) = Encode(TimeSpan.Zero);
(byte[][] redundant, double encodeRedundant) = Encode(TimeSpan.FromMilliseconds(500));
Report("Encode, 24 kbit/s", encode);
Report("Encode with 500 ms of deep redundancy", encodeRedundant);
Report("Decode", Decode(wide, 0, extend: false));
Report("Decode, speech enhancement (complexity 6)", Decode(wide, 6, extend: false));
Report("Decode, better enhancement (complexity 7)", Decode(wide, 7, extend: false));
Report("Decode, bandwidth extension (complexity 4)", Decode(wide, 4, extend: true));
Report("Conceal a lost packet", Conceal(wide, 0));
Report("Conceal a lost packet, neural (complexity 5)", Conceal(wide, 5));
(double read, double recover) = Recover(redundant);
Report("Read a packet's deep redundancy, once per gap", read);
Report("Recover a packet from it", recover);

static void Report(string what, double microseconds) =>
    Console.WriteLine(
        string.Create(
            CultureInfo.InvariantCulture,
            $"| {what} | {microseconds:F0} | {microseconds / 20_000:P1} |"
        )
    );

static double Median(List<double> times)
{
    times.Sort();
    return times[times.Count / 2];
}

static double Microseconds(long start) => Stopwatch.GetElapsedTime(start).TotalMicroseconds;

// The frequencies of a voice over a 120 Hz pitch that moves, in syllables, with a little noise.
static float[] Speech(int samples)
{
    Random random = new(7);
    float[] audio = new float[samples];
    double phase = 0;
    for (int i = 0; i < samples; i++)
    {
        double time = (double)i / Rate;
        phase += 2 * Math.PI * (120 + (25 * Math.Sin(2 * Math.PI * 0.7 * time))) / Rate;
        double value = 0;
        for (int harmonic = 1; harmonic <= 30; harmonic++)
        {
            double frequency = 120.0 * harmonic;
            double weight = 0;
            foreach (double formant in (ReadOnlySpan<double>)[600, 1_400, 2_600])
            {
                weight += Math.Exp(-Math.Pow((frequency - formant) / 250, 2));
            }

            value += weight * Math.Sin(harmonic * phase);
        }

        double syllable = 0.55 + (0.45 * Math.Sin(2 * Math.PI * 4 * time));
        audio[i] = (float)((0.12 * syllable * value) + (0.004 * ((random.NextDouble() * 2) - 1)));
    }

    return audio;
}

(byte[][] Packets, double Time) Encode(TimeSpan redundancy)
{
    using OpusEncoder encoder = new(Rate, 1, OpusApplication.Voip)
    {
        Bitrate = 24_000,
        Signal = OpusSignal.Voice,
        MaxBandwidth = OpusBandwidth.Wideband,
    };
    if (redundancy > TimeSpan.Zero)
    {
        encoder.UseModel(model);
        encoder.DeepRedundancy = redundancy;
        encoder.PacketLossPercentage = 20;
        encoder.Bitrate = 40_000;
    }

    byte[] packet = new byte[encoder.MaxPacketBytes];
    byte[][] packets = new byte[Packets][];
    List<double> times = [];
    for (int i = 0; i < Packets; i++)
    {
        long start = Stopwatch.GetTimestamp();
        int length = encoder.Encode(speech.AsSpan(i * Frame, Frame), packet);
        times.Add(Microseconds(start));
        packets[i] = packet[..length];
    }

    return (packets, Median(times));
}

OpusDecoder Decoder(int complexity)
{
    OpusDecoder decoder = new(Rate, 1) { Complexity = complexity };
    decoder.UseModel(model);
    return decoder;
}

double Decode(byte[][] packets, int complexity, bool extend)
{
    using OpusDecoder decoder = Decoder(complexity);
    decoder.BandwidthExtension = extend;
    float[] pcm = new float[Frame];
    List<double> times = [];
    foreach (byte[] packet in packets)
    {
        long start = Stopwatch.GetTimestamp();
        _ = decoder.Decode(packet, pcm);
        times.Add(Microseconds(start));
    }

    return Median(times);
}

// Every tenth packet is lost.
double Conceal(byte[][] packets, int complexity)
{
    using OpusDecoder decoder = Decoder(complexity);
    float[] pcm = new float[Frame];
    List<double> times = [];
    for (int i = 0; i < packets.Length; i++)
    {
        bool isLost = i % 10 == 9;
        long start = Stopwatch.GetTimestamp();
        _ = decoder.Decode(isLost ? [] : packets[i], pcm);
        if (isLost)
        {
            times.Add(Microseconds(start));
        }
    }

    return Median(times);
}

// Five packets are lost in every twenty.
(double Read, double Recover) Recover(byte[][] packets)
{
    const int Gap = 5;
    using OpusDecoder decoder = Decoder(5);
    using OpusDeepRedundancyDecoder reader = new(model);
    using OpusDeepRedundancy redundancy = new();
    float[] pcm = new float[Frame];
    List<double> reads = [];
    List<double> recoveries = [];
    for (int i = 0; i < packets.Length; i++)
    {
        if (i % 20 is >= 10 and < 10 + Gap)
        {
            continue;
        }

        if (i % 20 == 10 + Gap)
        {
            long start = Stopwatch.GetTimestamp();
            bool isFound = reader.Read(packets[i], redundancy, Gap * Frame, Rate);
            reads.Add(Microseconds(start));
            for (int lost = Gap; isFound && lost > 0; lost--)
            {
                if (lost * Frame <= redundancy.AvailableSamples)
                {
                    start = Stopwatch.GetTimestamp();
                    _ = decoder.DecodeDeepRedundancy(redundancy, lost * Frame, pcm);
                    recoveries.Add(Microseconds(start));
                }
            }
        }

        _ = decoder.Decode(packets[i], pcm);
    }

    return (Median(reads), Median(recoveries));
}
