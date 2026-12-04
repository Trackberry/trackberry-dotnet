using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Trackberry.Http
{
    /// <summary>
    /// Turns every answer outside 2xx, once the retries are spent, into a
    /// <see cref="TrackberryException"/>, so a generated method either returns a success or
    /// throws: no "check IsOk" on every call.
    /// </summary>
    internal sealed class ErrorHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;

            using (response)
            {
                var body = response.Content == null
                    ? null
                    : await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                throw TrackberryException.FromResponse(response, body);
            }
        }
    }
}
