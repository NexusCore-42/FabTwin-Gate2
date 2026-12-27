using System.Collections.Immutable;
using FabTwin.Contracts;
using FabTwin.Contracts.Gate2;

namespace FabTwin.ProcessControl;

// Synthetic wafer-to-wafer demonstration. No process constants are fab calibrations.
public sealed record EtchProfile(int Version,string Recipe,int Revision,string Mode,decimal Target,
    decimal Nominal,decimal Gain,decimal Lambda,decimal Step,decimal Min,decimal Max,decimal Drift,
    decimal ProcessNoise,decimal MeasurementNoise,decimal Lsl,decimal Usl,decimal Center,decimal MrBar,
    decimal PressureLow,decimal PressureHigh,int Consecutive,decimal Spike,int Delay,bool Hold)
{
    public bool Valid => Version==1 && Mode is "Off" or "MonitorOnly" or "Auto" &&
        Revision>0 && !string.IsNullOrWhiteSpace(Recipe) && Gain is >=0.01m and <=10 &&
        Lambda is >0 and <=1 && Step is >0 and <=100 && Min>0 && Min<Nominal && Nominal<Max && Max<=1000 &&
        Drift is >=-5 and <=5 && ProcessNoise is >=0 and <=10 && MeasurementNoise is >=0 and <=10 &&
        Lsl>0 && Lsl<Target && Target<Usl && Usl<=10000 && Center>0 && Center<10000 &&
        MrBar is >0 and <100 && PressureLow>0 && PressureLow<50 && PressureHigh is >50 and <100 &&
        Consecutive is >=1 and <=12 && Spike is >0 and <=100 && Delay is 0 or 1;
}

public record EtchSeed(EtchProfile Profile,ulong Seed,RecipeRelease Release);
public record Sensor(int Index,long Time,decimal Temperature,decimal? Pressure,decimal Rf,decimal Flow);
public record Detection(string Code,string Signal,int First,int Last,decimal? Observed,decimal Limit,string Action);
public record SpcPoint(decimal? Mr,bool Ooc,bool Oos,ImmutableArray<string> Rules);
public record Adjustment(int Source,decimal Previous,decimal Estimate,decimal Requested,decimal Limited,
    decimal Next,string Reason,bool Saturated);
public record Measurement(long Time,decimal? Measured,SpcPoint? Spc,Adjustment Decision);
public record EtchRun(int Number,string RunId,string Lot,string Carrier,string Wafer,RecipeSnapshot Snapshot,
    long Started,long SegmentStart,long Elapsed,long WorkVersion,string Status,string Disturbance,
    decimal Drift,decimal Input,int? Source,ImmutableArray<Sensor> Samples,
    ImmutableArray<Detection> Detections,decimal? Actual=null,long? Completed=null,Measurement? Result=null)
{
    public string Key=>"etch/run/"+RunId;
}

public static class EtchModel
{
    // Separate keyed streams keep OFF and AUTO paired regardless of event/command counts.
    static decimal Noise(ulong seed,int ordinal,string channel,int index=0)
    {
        var hash=CanonicalJson.Hash(new {seed,ordinal,channel,index});
        return Convert.ToUInt32(hash[..8],16)*2m/uint.MaxValue-1;
    }

    public static EtchRun Sample(EtchRun run,ulong seed,long now)
    {
        long duration=run.Snapshot.Body.DurationUs;
        var samples=run.Samples;
        for(int i=samples.Length;i<12;i++)
        {
            long at=duration/12*i+duration%12*i/12;
            long time=run.SegmentStart+at-run.Elapsed;
            if(time>now)break;
            decimal Wiggle(string channel)=>decimal.Round(Noise(seed,run.Number,channel,i)*0.2m,3);
            var pressure=50+run.Drift*0.4m+(run.Disturbance=="Pressure" && i is >=3 and <=9 ? 10:0);
            decimal rf=run.Input+(run.Disturbance=="Spike" && i==5?20:0);
            samples=samples.Add(new(i,time,65+Wiggle("T"),
                run.Disturbance=="Dropout" && i is >=4 and <=7 ? null : pressure+Wiggle("P"),
                rf+Wiggle("R"),80+Wiggle("F")));
        }
        return run with {Samples=samples};
    }

    public static decimal Depth(EtchSeed seed,EtchRun run)
    {
        var p=seed.Profile;
        // Physical excursions affect the depth. A disconnected sensor affects only observability.
        decimal excursion=run.Disturbance switch {"Pressure"=>-7,"Spike"=>p.Gain*20/12,_=>0};
        return decimal.Round(p.Target+p.Gain*(run.Input-p.Nominal)+run.Drift+excursion+
            p.ProcessNoise*Noise(seed.Seed,run.Number,"process"),4);
    }

    public static decimal? Measure(EtchSeed seed,EtchRun run) =>
        run.Samples.Any(s=>s.Pressure==null) ? null :
        decimal.Round(run.Actual!.Value+seed.Profile.MeasurementNoise*Noise(seed.Seed,run.Number,"measure"),4);
}
