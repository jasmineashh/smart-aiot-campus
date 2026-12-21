using System.Net.Http.Json;

namespace Campus.Api.Services;

public sealed record ForecastEstimate(int HorizonMinutes,DateTimeOffset TargetAt,int AvailableSpaces);
public sealed record ForecastModelResult(int Version,string Status,DateTimeOffset AsOf,int Capacity,
    ForecastEstimate[] Estimates,bool DailyLagAvailable,bool WeeklyLagAvailable);
public sealed record ForecastZoneResult(ForecastZone Zone,string Status,ForecastModelResult? Prediction);

public sealed class ParkingForecastClient(HttpClient client,IConfiguration configuration,TimeProvider clock)
{
    private static readonly Uri Endpoint=new("http://127.0.0.1:8766/v1/forecast");
    private static readonly string[] Statuses=["Available","InsufficientHistory","Stale","OutsideBenchmarkHours"];

    public async Task<ForecastZoneResult> PredictAsync(ForecastZone zone,IReadOnlyList<ForecastObservation> history,CancellationToken ct)
    {
        if(zone.Capacity<=0) return new(zone,"NoUsableCapacity",null);
        if(zone.Latest is null) return new(zone,"NoObservations",null);
        if(zone.Latest.Capacity!=zone.Capacity) return new(zone,"CapacityChanged",null);
        var age=clock.GetUtcNow()-zone.Latest.ObservedAt;
        if(age<TimeSpan.Zero || age>TimeSpan.FromMinutes(10)) return new(zone,"Stale",null);
        if(history.Count==0 || history[^1]!=zone.Latest) return new(zone,"ObservationChanged",null);
        var key=configuration["ParkingForecast:ServiceKey"];
        if(string.IsNullOrEmpty(key)||key.Length<32||key.Length>128||key.Any(ch=>ch<33||ch>126))
            return new(zone,"ServiceUnavailable",null);
        using var request=new HttpRequestMessage(HttpMethod.Post,Endpoint);
        request.Headers.Add("X-Forecast-Service-Key",key);
        request.Content=JsonContent.Create(new { version=1,capacity=zone.Capacity,observations=history });
        try
        {
            using var response=await client.SendAsync(request,ct);
            if(!response.IsSuccessStatusCode) return new(zone,"ServiceUnavailable",null);
            var result=await response.Content.ReadFromJsonAsync<ForecastModelResult>(cancellationToken:ct);
            if(result is null || !ValidResponse(result,zone)) return new(zone,"ServiceUnavailable",null);
            if(clock.GetUtcNow()-zone.Latest.ObservedAt>TimeSpan.FromMinutes(10)) return new(zone,"Stale",null);
            return new(zone,result.Status,result);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch {return new(zone,"ServiceUnavailable",null);}
    }

    public static bool ValidResponse(ForecastModelResult result,ForecastZone zone)
    {
        if(result.Version!=1 || zone.Latest is null || result.AsOf!=zone.Latest.ObservedAt ||
           result.Capacity!=zone.Capacity || !Statuses.Contains(result.Status) || result.Estimates is null)
            return false;
        if(result.Status!="Available") return result.Estimates.Length==0;
        return result.Estimates.Length==2 && result.Estimates.All(e=>e is not null &&
            e.HorizonMinutes is 30 or 60 && e.AvailableSpaces>=0 && e.AvailableSpaces<=zone.Capacity &&
            e.TargetAt==result.AsOf.AddMinutes(e.HorizonMinutes)) &&
            result.Estimates.Select(e=>e.HorizonMinutes).Distinct().Count()==2;
    }
}
