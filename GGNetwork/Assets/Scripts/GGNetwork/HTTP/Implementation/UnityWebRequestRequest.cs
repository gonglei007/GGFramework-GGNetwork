using System;
using System.Collections;
using System.Collections.Generic;
using SimpleJson;
using UnityEngine;
using GGFramework.GGNetwork;
using GGFramework.GGNetwork.Transport;

// Legacy envelope/policy bridge. The native transport and disposal are shared
// with the hosted raw API; legacy headers and OnRequestFinished policy stay here.
internal class UnityWebRequestRequest : HTTPRequest
{
    Uri originalUri;
    volatile States state = States.Initial;
    string exceptionMessage;
    RawHttpRequest descriptor;
    RawHttpResponse response;
    HttpNetworkSystem.ExceptionAction exceptionAction;
    Action<JsonObject> callback;
    public UnityWebRequestRequest(Uri uri) { originalUri = uri; }
    public override Uri GetUri() => originalUri;
    public override Uri GetCurrentUri() => response != null && Uri.TryCreate(response.Url, UriKind.Absolute, out var uri) ? uri : originalUri;
    public override States GetState() => state;
    public override string GetExceptionMessage() => string.IsNullOrEmpty(exceptionMessage) ? "Request Finished with Error! No Exception" : exceptionMessage;
    Dictionary<string, string> Common()
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (HttpNetworkSystem.Token != null) headers["Authorization"] = "Bearer " + HttpNetworkSystem.Token;
        if (NetworkConst.deviceUID != null) headers["x-deviceId"] = NetworkConst.deviceUID;
        if (NetworkConst.channel != null) headers["x-channel"] = NetworkConst.channel;
        if (NetworkConst.clientVersion != null) headers["x-version"] = NetworkConst.clientVersion;
        return headers;
    }
    public override HTTPRequest CreatePostRequest(Uri uri, string contentType, byte[] bytes, HTTPForm form, HttpNetworkSystem.ExceptionAction action, Action<JsonObject> done)
    {
        originalUri = uri; response = null;
        var headers = Common(); var unityForm = form?.GetUnityForm();
        if (unityForm != null) { bytes = unityForm.data; foreach (var h in unityForm.headers) headers[h.Key] = h.Value; }
        else if (!string.IsNullOrEmpty(contentType)) headers["Content-Type"] = contentType;
        descriptor = new RawHttpRequest(uri.AbsoluteUri, "POST", bytes, headers, Math.Max(0, ServiceCenter.HttpRequestTimeout));
        exceptionAction = action; callback = done; return this;
    }
    public override HTTPRequest CreateGetRequest(Uri uri, HttpNetworkSystem.ExceptionAction action, Action<JsonObject> done)
    {
        originalUri = uri; response = null;
        descriptor = new RawHttpRequest(uri.AbsoluteUri, "GET", null, Common(), Math.Max(0, ServiceCenter.HttpRequestTimeout));
        exceptionAction = action; callback = done; return this;
    }
    public override void SendRequest()
    { HttpRequestDriver.Enqueue(() => HttpRequestDriver.Instance.StartCoroutineSafe(SendCoroutine())); }
    IEnumerator SendCoroutine()
    {
        state = States.Processing; exceptionMessage = null;
        if (descriptor == null)
        {
            state = States.Error;
            exceptionMessage = "webRequest is null.";
            HttpNetworkSystem.Instance.OnRequestFinished(this, new UnityWebRequestResponse(), exceptionAction, callback);
            yield break;
        }

        using (var client = new RawHttpClient())
        using (var exchange = client.Create(descriptor))
        {
            yield return exchange.Send(); response = exchange.Response;
            if (response.Cancelled) state = States.Aborted;
            else if (response.Result == UnityEngine.Networking.UnityWebRequest.Result.Success || response.Result == UnityEngine.Networking.UnityWebRequest.Result.ProtocolError) state = States.Finished;
            else
            {
                state = response.Error != null && (response.Error.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0 || response.Error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) ? States.TimedOut : States.Error;
                exceptionMessage = "Request Finished with Error! " + (response.Error ?? "No Exception");
            }
            // Keep the original high-level parsing/error policy out of raw clients.
            var system = HttpNetworkSystem.Instance;
            if (system) system.OnRequestFinished(this, new UnityWebRequestResponse(response), exceptionAction, callback);
        }
    }
}
