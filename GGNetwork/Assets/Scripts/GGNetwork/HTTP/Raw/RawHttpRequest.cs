using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using UnityEngine.Networking;

namespace GGFramework.GGNetwork.Transport
{
    public sealed class RawHttpRequest
    {
        sealed class Part : IMultipartFormSection
        {
            public string sectionName {get;}
            public byte[] sectionData {get;}
            public string fileName {get;}
            public string contentType {get;}
            public Part(IMultipartFormSection p)
            {
                if(p==null)throw new ArgumentException("Null multipart section.");
                sectionName=p.sectionName;sectionData=(byte[])(p.sectionData??Array.Empty<byte>()).Clone();fileName=p.fileName;contentType=p.contentType;
            }
        }
        readonly byte[] body;
        readonly List<IMultipartFormSection> parts;
        public string Url {get;}
        public string Method {get;}
        public int TimeoutSeconds {get;}
        public int? RedirectLimit { get; }
        public bool ExplicitCookiesOnly {get;}
        public IReadOnlyDictionary<string,string> Headers {get;}
        public RawHttpRequest(string url,string method="GET",byte[] body=null,IEnumerable<KeyValuePair<string,string>> headers=null,int timeoutSeconds=0,bool explicitCookiesOnly=false,IEnumerable<IMultipartFormSection> multipart=null, int? redirectLimit=null)
        {
            if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||(uri.Scheme!=Uri.UriSchemeHttp&&uri.Scheme!=Uri.UriSchemeHttps))throw new ArgumentException("An absolute HTTP(S) URL is required.",nameof(url));
            if(string.IsNullOrEmpty(method)||method.Any(c=>c<'A'||c>'Z'))throw new ArgumentException("An uppercase HTTP method is required.",nameof(method));
            if(timeoutSeconds<0)throw new ArgumentOutOfRangeException(nameof(timeoutSeconds));
            if (redirectLimit < 0) throw new ArgumentOutOfRangeException(nameof(redirectLimit));
            if(body!=null&&multipart!=null)throw new ArgumentException("Choose raw bytes or multipart sections.");
            if(multipart!=null&&method!="POST")throw new ArgumentException("Multipart transport requires POST.");
            Url=url;Method=method;TimeoutSeconds=timeoutSeconds;ExplicitCookiesOnly=explicitCookiesOnly;
            RedirectLimit = redirectLimit;
            this.body=body==null?null:(byte[])body.Clone();
            parts=multipart?.Select(p=>(IMultipartFormSection)new Part(p)).ToList();
            var copy=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            if(headers!=null)foreach(var h in headers)copy.Add(h.Key,h.Value);
            Headers=new ReadOnlyDictionary<string,string>(copy);
        }
        internal UnityWebRequest Build()
        {
            var request=parts!=null?UnityWebRequest.Post(Url,parts):new UnityWebRequest(Url,Method);
            try
            {
                if(request.downloadHandler==null)request.downloadHandler=new DownloadHandlerBuffer();
                if(body!=null)request.uploadHandler=new UploadHandlerRaw(body);
                request.timeout=TimeoutSeconds;
                if (RedirectLimit.HasValue) request.redirectLimit = RedirectLimit.Value;
                if(ExplicitCookiesOnly)UnityWebRequest.ClearCookieCache(new Uri(Url));
                foreach(var h in Headers)request.SetRequestHeader(h.Key,h.Value);
                return request;
            }
            catch{request.Dispose();throw;}
        }
    }
}
