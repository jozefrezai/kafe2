using System.Net;
using System.Text;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Bounded common HTTP transport. Live callers are intentionally not registered while providers are unverified.</summary>
internal static class RestaurantModelHttpWire
{
    internal static SocketsHttpHandler CreateProviderHandler()=>new()
    {
        AllowAutoRedirect=false,
        UseCookies=false,
        UseProxy=false,
        AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=TimeSpan.FromSeconds(2),
        MaxResponseHeadersLength=16,
        PooledConnectionLifetime=TimeSpan.FromMinutes(2)
    };

    internal static async Task<RestaurantTextEnvelope> SendAsync(HttpClient client,HttpRequestMessage message,
        int outputTokens,int totalTokens,TimeSpan timeout,CancellationToken ct)
    {
        const int maxResponseBytes=16384;
        if(timeout<=TimeSpan.Zero || timeout>TimeSpan.FromSeconds(3))
            return new(RestaurantTextEnvelopeState.Invalid);
        ct.ThrowIfCancellationRequested();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var response=await client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            var status=(int)response.StatusCode;
            if(status!=200) return RestaurantModelCommonEnvelope.Read(status,null,totalTokens);
            if(!string.Equals(response.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase) ||
                response.Content.Headers.ContentLength>maxResponseBytes)
                return new(RestaurantTextEnvelopeState.Invalid);
            await using var stream=await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer=new byte[maxResponseBytes+1];
            var count=0;
            while(count<buffer.Length)
            {
                var chunk=await stream.ReadAsync(buffer.AsMemory(count),limit.Token);
                if(chunk==0) break;
                count+=chunk;
            }
            if(count>maxResponseBytes) return new(RestaurantTextEnvelopeState.Invalid);
            var json=new UTF8Encoding(false,true).GetString(buffer,0,count);
            return RestaurantModelCommonEnvelope.Read(status,json,totalTokens,outputTokens);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested)
        {
            return new(RestaurantTextEnvelopeState.ProviderUnavailable);
        }
        catch(DecoderFallbackException)
        {
            return new(RestaurantTextEnvelopeState.Invalid);
        }
        catch(HttpRequestException)
        {
            return new(RestaurantTextEnvelopeState.ProviderUnavailable);
        }
        catch(IOException)
        {
            return new(RestaurantTextEnvelopeState.ProviderUnavailable);
        }
    }
}
