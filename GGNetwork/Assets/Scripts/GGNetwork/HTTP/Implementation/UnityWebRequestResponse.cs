using UnityEngine.Networking;
using GGFramework.GGNetwork;
using GGFramework.GGNetwork.Transport;

internal class UnityWebRequestResponse : HTTPResponse
{
    readonly RawHttpResponse response;
    public UnityWebRequestResponse() { }
    public UnityWebRequestResponse(UnityWebRequest request) { if (request != null) response = RawHttpResponse.Capture(request); }
    public UnityWebRequestResponse(RawHttpResponse response) { this.response = response; }
    public override bool IsSuccess() => response?.Succeeded ?? false;
    public override int GetStatusCode() => (int)(response?.StatusCode ?? 0);
    public override string GetData() => response?.Text;
    public override string GetMessage() => response == null ? null : string.IsNullOrEmpty(response.Error) ? response.Result.ToString() : response.Error;
}
