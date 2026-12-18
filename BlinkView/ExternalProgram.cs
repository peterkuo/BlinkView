using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BlinkView {
    sealed class ExternalProgram {
        public string Name="",Executable="",Arguments="";
        public bool AskArguments;

        public string[] ToSettings() {return new[]{Name,Executable,Arguments,AskArguments?"1":"0"};}

        public static ExternalProgram[] ReadSettings(string[][] entries,string legacyExecutable) {
            if(entries==null) {
                if(String.IsNullOrWhiteSpace(legacyExecutable))return new ExternalProgram[0];
                entries=new[]{new[]{Path.GetFileNameWithoutExtension(legacyExecutable),legacyExecutable}};
            }
            return entries.Where(entry=>entry!=null&&entry.Length>=2&&!String.IsNullOrWhiteSpace(entry[1]))
                .Select(entry=>new ExternalProgram {
                    Name=entry[0]??Path.GetFileNameWithoutExtension(entry[1]),Executable=entry[1],Arguments=entry.Length>2?entry[2]??"":"",
                    AskArguments=entry.Length>3&&entry[3]=="1"
                }).ToArray();
        }
    }

    static class ExternalCommandLine {
        const string FilePlaceholder="{file}";

        public static string Build(string arguments,string picturePath) {
            var words=Split(arguments??"");
            bool placed=false;
            for(int i=0;i<words.Count;i++) {
                if(!words[i].Contains(FilePlaceholder))continue;
                words[i]=words[i].Replace(FilePlaceholder,picturePath);
                placed=true;
            }
            if(!placed)words.Add(picturePath);
            return String.Join(" ",words.Select(Quote));
        }

        internal static List<string> Split(string commandLine) {
            var words=new List<string>();
            int index=0;
            while(index<commandLine.Length) {
                while(index<commandLine.Length&&IsSeparator(commandLine[index]))index++;
                if(index==commandLine.Length)break;
                var word=new StringBuilder();
                bool quoted=false;
                while(index<commandLine.Length&&(quoted||!IsSeparator(commandLine[index]))) {
                    int slashes=0;
                    while(index<commandLine.Length&&commandLine[index]=='\\'){slashes++;index++;}
                    if(index<commandLine.Length&&commandLine[index]=='"') {
                        word.Append('\\',slashes/2);
                        index++;
                        if(slashes%2!=0)word.Append('"');
                        else if(quoted&&index<commandLine.Length&&commandLine[index]=='"') {
                            word.Append('"');index++;
                        } else quoted=!quoted;
                    } else {
                        word.Append('\\',slashes);
                        if(index==commandLine.Length||!quoted&&IsSeparator(commandLine[index]))break;
                        word.Append(commandLine[index++]);
                    }
                }
                words.Add(word.ToString());
            }
            return words;
        }

        static bool IsSeparator(char character) {return character==' '||character=='\t';}

        static string Quote(string argument) {
            if(argument.Length>0&&!argument.Any(c=>IsSeparator(c)||c=='"'))return argument;
            var output=new StringBuilder().Append('"');
            int slashes=0;
            foreach(char character in argument) {
                if(character=='\\'){slashes++;continue;}
                output.Append('\\',character=='"'?slashes*2+1:slashes);
                output.Append(character);
                slashes=0;
            }
            return output.Append('\\',slashes*2).Append('"').ToString();
        }
    }
}
