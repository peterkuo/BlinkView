using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BlinkViewPlugins {
    public static class Google {
        public static string BuildWebUrl(string target,string text) {
            return "https://translate.google.com/?sl=auto&tl="+Uri.EscapeDataString(target)+
                "&op=translate"+(text==null?"":"&text="+Uri.EscapeDataString(text));
        }

        // Kept for hosts through 0.99.1316.
        const string Endpoint="https://translation.googleapis.com/language/translate/v2";
        public static string Translate(string text,string source,string target,string key,CancellationToken token) {
            var serializer=new JavaScriptSerializer();
            var result=new StringBuilder();
            for(int offset=0;offset<text.Length;) {
                token.ThrowIfCancellationRequested();
                int length=Math.Min(4500,text.Length-offset);
                string separator="";
                if(offset+length<text.Length) {
                    int split=text.LastIndexOfAny(new[]{'\n',' '},offset+length-1,length);
                    if(split>offset+length/2) {length=split-offset;separator=text[split].ToString();}
                    else if(Char.IsHighSurrogate(text[offset+length-1]))length--;
                }
                var body=new Dictionary<string,string>{{"q",text.Substring(offset,length)},{"target",target},{"format","text"}};
                if(!String.IsNullOrEmpty(source))body["source"]=source;
                var payload=Encoding.UTF8.GetBytes(serializer.Serialize(body));
                var request=(HttpWebRequest)WebRequest.Create(Endpoint);
                request.Method="POST";
                request.ContentType="application/json; charset=utf-8";
                request.Headers["X-Goog-Api-Key"]=key;
                request.Timeout=request.ReadWriteTimeout=25000;
                request.ContentLength=payload.Length;
                using(token.Register(request.Abort)) {
                    using(var stream=request.GetRequestStream())stream.Write(payload,0,payload.Length);
                    using(var response=request.GetResponse())
                    using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8)) {
                        var doc=serializer.Deserialize<GoogleResult>(reader.ReadToEnd());
                        if(doc==null||doc.data==null||doc.data.translations==null||doc.data.translations.Length!=1||
                            doc.data.translations[0].translatedText==null)throw new InvalidDataException();
                        result.Append(WebUtility.HtmlDecode(doc.data.translations[0].translatedText)).Append(separator);
                    }
                }
                offset+=length+separator.Length;
            }
            return result.ToString();
        }
        sealed class GoogleResult {public GoogleData data {get;set;}}
        sealed class GoogleData {public GoogleText[] translations {get;set;}}
        sealed class GoogleText {public string translatedText {get;set;}}
    }

}
