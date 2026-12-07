using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using UnityEngine.Networking;

namespace GGFramework.GGNetwork.Transport
{
    public sealed class RawHttpResponse
    {
        readonly byte[] bytes;
        public string Url {get;}
        public long StatusCode {get;}
        public UnityWebRequest.Result Result {get;}
        public bool Succeeded=>Result==UnityWebRequest.Result.Success;
        public bool Cancelled {get;}
        public string Error {get;}
        public string Text {get;}
        public ulong DownloadedBytes {get;}
        public int CompletionThreadId {get;}
        public IReadOnlyDictionary<string,string> Headers {get;}
        public byte[] Bytes=>(byte[])bytes.Clone();
        RawHttpResponse(string url,long code,UnityWebRequest.Result result,string error,string text,byte[] bytes,ulong downloaded,IDictionary<string,string> headers,bool cancelled)
        {
            Url=url;StatusCode=code;Result=result;Error=error;Text=text??"";this.bytes=(byte[])(bytes??Array.Empty<byte>()).Clone();DownloadedBytes=downloaded;Cancelled=cancelled;
            var copy=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);if(headers!=null)foreach(var h in headers)copy[h.Key]=h.Value;
            Headers=new ReadOnlyDictionary<string,string>(copy);CompletionThreadId=Thread.CurrentThread.ManagedThreadId;
        }
        public string Header(string name)=>Headers.TryGetValue(name,out var value)?value:null;
        public static RawHttpResponse Capture(UnityWebRequest request)=>new RawHttpResponse(request.url,request.responseCode,request.result,request.error,request.downloadHandler?.text,request.downloadHandler?.data,request.downloadedBytes,request.GetResponseHeaders(),false);
        internal static RawHttpResponse Aborted(string url)=>new RawHttpResponse(url,0,UnityWebRequest.Result.ConnectionError,"Request aborted.","",null,0,null,true);
        internal static RawHttpResponse Failed(string url,string error)=>new RawHttpResponse(url,0,UnityWebRequest.Result.ConnectionError,error,"",null,0,null,false);
    }
}
