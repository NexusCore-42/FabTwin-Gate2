using System.Collections.Immutable;

namespace FabTwin.ProcessControl;

public static class Quality
{
    public static ImmutableArray<Detection> Detect(EtchProfile p,ImmutableArray<Sensor> samples,decimal? priorMean)
    {
        var alerts=ImmutableArray.CreateBuilder<Detection>();
        string action=p.Hold?"BlockNextRun":"Notify";
        void Interval(string code,string signal,Func<int,bool> matches,int minimum,decimal limit,Func<int,decimal?> value)
        {
            for(int i=0;i<samples.Length;)
            {
                if(!matches(i)){i++;continue;}
                int start=i++;
                while(i<samples.Length && matches(i))i++;
                if(i-start>=minimum)
                    alerts.Add(new(code,signal,start,i-1,value(start+minimum-1),limit,action));
            }
        }
        Interval("PressureHigh","Pressure",i=>samples[i].Pressure>p.PressureHigh,p.Consecutive,p.PressureHigh,i=>samples[i].Pressure);
        Interval("PressureLow","Pressure",i=>samples[i].Pressure<p.PressureLow,p.Consecutive,p.PressureLow,i=>samples[i].Pressure);
        decimal Delta(int i)=>Math.Abs(samples[i].Rf-samples[i-1].Rf);
        Interval("RFPowerSpike","RF",i=>i>0 && Delta(i)>p.Spike,1,p.Spike,DeltaValue);
        decimal? DeltaValue(int i)=>Delta(i);
        Interval("SensorMissing","Pressure",i=>samples[i].Pressure==null,1,1,_=>null);
        if(Mean(samples) is { } mean && priorMean is { } old && Math.Abs(mean-50)>1 && (mean-50)*(old-50)>1)
            alerts.Add(new("ProcessDrift","Pressure",0,samples.Length-1,mean,1,"Notify"));
        return alerts.ToImmutable();
    }
    public static decimal? Mean(ImmutableArray<Sensor> samples)=>
        samples.IsEmpty || samples.Any(x=>x.Pressure==null)?null:samples.Average(x=>x.Pressure);

    public static (decimal Center,decimal MrBar)? Baseline(IReadOnlyList<decimal> values)
    {
        if(values.Count<2)return null;
        var mr=values.Zip(values.Skip(1),(x,y)=>Math.Abs(x-y)).Average();
        return mr==0?null:(values.Average(),mr);
    }

    public static SpcPoint Evaluate(EtchProfile p,ImmutableArray<decimal> history,decimal x)
    {
        var rules=ImmutableArray.CreateBuilder<string>();
        decimal? mr=history.IsEmpty?null:Math.Abs(x-history[^1]);
        var sequence=history.Add(x);
        if(Math.Abs(x-p.Center)>3*p.MrBar/1.128m)rules.Add("I");
        if(sequence.Length>=8 && (sequence.TakeLast(8).All(y=>y>p.Center)||sequence.TakeLast(8).All(y=>y<p.Center)))
            rules.Add("Side8");
        if(sequence.Length>=6)
        {
            var six=sequence.TakeLast(6).ToArray();
            var steps=six.Zip(six.Skip(1),(a,b)=>b-a).ToArray();
            if(steps.All(d=>d>0)||steps.All(d=>d<0))rules.Add("Trend6");
        }
        if(mr>3.267m*p.MrBar)rules.Add("MR");
        bool ooc=rules.Count!=0,oos=x<p.Lsl||x>p.Usl;
        if(oos)rules.Add("Spec");
        return new(mr,ooc,oos,rules.ToImmutable());
    }

    // No access to physical disturbance, actual depth or future runs.
    public static Adjustment Decide(EtchProfile p,int n,decimal input,decimal estimate,decimal? measured,bool severe)
    {
        if(!p.Valid)throw new ArgumentException("Invalid profile");
        if(measured==null || severe || p.Mode=="Off")
            return new(n,estimate,estimate,input,input,input,measured==null?"Missing":severe?"Excluded":"Off",false);
        decimal observed=measured.Value-p.Target-p.Gain*(input-p.Nominal);
        decimal next=decimal.Round(p.Lambda*observed+(1-p.Lambda)*estimate,5);
        decimal request=decimal.Round(p.Nominal-next/p.Gain,5);
        decimal stepped=Math.Clamp(request,input-p.Step,input+p.Step);
        decimal limited=Math.Clamp(stepped,p.Min,p.Max);
        return new(n,estimate,next,request,limited,p.Mode=="Auto"?limited:input,
            p.Mode=="MonitorOnly"?"MonitorOnly":stepped!=limited?"Saturated":request!=stepped?"Step":"Auto",
            stepped!=limited);
    }
}
