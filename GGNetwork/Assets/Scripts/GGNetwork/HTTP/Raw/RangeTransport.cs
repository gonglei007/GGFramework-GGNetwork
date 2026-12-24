using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace GGFramework.GGNetwork.Transport
{
    // A single bounded attempt. The caller owns the scratch path, validator and retry policy.
    public sealed class TransferFailure : IOException
    {
        public int Status { get; }
        public TimeSpan? RetryAfter { get; }
        public bool DiscardPartial { get; }
        public TransferFailure(string reason, int status = 0, bool discard = false,
            TimeSpan? after = null, Exception cause = null) : base(reason, cause)
        {
            Status = status;
            RetryAfter = after;
            DiscardPartial = discard;
        }
    }

    // Desktop / Android. Use a separate owner per download session. Does not change global TLS settings.
    public sealed class RangeTransport : IDisposable
    {
        private readonly HttpClient client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None
        }) { Timeout = Timeout.InfiniteTimeSpan };

        public void Dispose() => client.Dispose();

        // part must belong exclusively to the caller. A positive offset is only safe with
        // immutable, digest-pinned content and an exact final length. Never expose part as live.
        public async Task ReceiveAsync(Uri url, string part, long offset, long length, long limit,
            int timeoutSeconds, CancellationToken token, Action<int> received = null, byte[] post = null)
        {
            if (!(url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) ||
                url.UserInfo.Length != 0 || url.Fragment.Length != 0) throw new ArgumentException("Invalid HTTP origin");
            if (limit <= 0 || offset < 0 || length > limit || timeoutSeconds <= 0 ||
                offset > 0 && (offset >= length || post != null)) throw new ArgumentOutOfRangeException();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
            var ct = deadline.Token;
            using var request = new HttpRequestMessage(post == null ? HttpMethod.Get : HttpMethod.Post, url);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (post != null)
            {
                request.Content = new ByteArrayContent(post);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                    .ConfigureAwait(false);
                int code = (int)response.StatusCode;
                if (code != 200 && code != 206)
                {
                    var retry = response.Headers.RetryAfter;
                    throw new TransferFailure("HTTP " + code, code, code == 416,
                        retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow));
                }
                var headers = response.Content.Headers;
                // An ignored Range is a whole new body. Never append it to the existing prefix.
                if (code == 200) offset = 0;
                else
                {
                    var range = headers.ContentRange;
                    if (offset == 0 || range == null || range.Unit != "bytes" ||
                        range.From != offset || range.To != length - 1 || range.Length != length)
                        throw new TransferFailure("Invalid Content-Range", code, true);
                }
                if (headers.ContentEncoding.Count != 0 && !headers.ContentEncoding.Contains("identity"))
                    throw new TransferFailure("Unexpected content encoding", code);
                long expected = length >= 0 ? length : limit;
                if (headers.ContentLength is long size &&
                    (size > expected - offset || length >= 0 && size != length - offset))
                    throw new TransferFailure("Invalid Content-Length", code);

                using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var abort = ct.Register(input.Dispose);
                using var output = new FileStream(part, offset > 0 ? FileMode.Append : FileMode.Create,
                    FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
                if (output.Length != offset) throw new IOException("Partial file changed");
                var buffer = new byte[65536];
                long written = offset;
                for (;;)
                {
                    ct.ThrowIfCancellationRequested();
                    int count;
                    try { count = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false); }
                    catch (IOException e) { throw new TransferFailure("Interrupted response", cause: e); }
                    if (count == 0) break;
                    received?.Invoke(count);
                    if (count > expected - written) throw new TransferFailure("Response exceeds limit", code, true);
                    await output.WriteAsync(buffer, 0, count, ct).ConfigureAwait(false);
                    written += count;
                }
                if (length >= 0 && written != length || headers.ContentLength is long total && total != written - offset)
                    throw new TransferFailure("Truncated response");
            }
            catch (Exception) when (token.IsCancellationRequested) { throw new OperationCanceledException(token); }
            catch (Exception e) when (ct.IsCancellationRequested || e is HttpRequestException || e is WebException)
            {
                throw new TransferFailure("Network failure or timeout", cause: e);
            }
        }
    }
}
