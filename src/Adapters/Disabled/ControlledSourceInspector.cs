using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using AI.SQG.Adapters.Abstractions;
namespace AI.SQG.Adapters.Disabled;

// Static bytes only: never extract, invoke build tools, import modules or execute source.
public sealed class ControlledSourceInspector : IControlledSourceInspector
{
    public SourceInspection Inspect(byte[] package)
    {
        if(package.Length is 0 or >20*1024*1024)throw new ArgumentException("程式ZIP最多20MiB。");
        var files=new List<string>();var issues=new List<SourceIssue>();var hashes=new Dictionary<string,string>();long total=0;var skipped=0;
        try{
            using var zip=new ZipArchive(new MemoryStream(package),ZipArchiveMode.Read);
            if(zip.Entries.Count>500)throw new ArgumentException("ZIP檔案數超過500，請只提供本次程式原始碼。");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in zip.Entries){
                var name=entry.FullName.Replace('\\','/');
                if(name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl) || name.Split('/').Any(x=>x is ".." or ".") || ((entry.ExternalAttributes>>16)&0xF000)==0xA000)
                    throw new ArgumentException("ZIP包含不安全路徑或連結，未讀取其中程式。");
                if(entry.Name.Length==0)continue;
                if(!seen.Add(name))throw new ArgumentException("ZIP有重複檔名，無法建立可靠證據。");
                total+=entry.Length;if(entry.Length>2*1024*1024 || total>50*1024*1024)throw new ArgumentException("ZIP展開量超過受控靜態檢查上限。");
                if(name.Split('/').Any(x=>x is "bin" or "obj" or ".git" or "node_modules") || !new[]{".cs",".razor",".py",".js",".ts",".sql",".ps1",".cpp",".h",".java",".json",".xml",".md",".txt",".yml",".yaml"}.Contains(Path.GetExtension(name).ToLowerInvariant())){skipped++;continue;}
                using var input=entry.Open();using var memory=new MemoryStream();var buffer=new byte[8192];int read;long actual=0;
                while((read=input.Read(buffer))>0){actual+=read;if(actual>entry.Length || actual>2*1024*1024)throw new ArgumentException("ZIP大小資訊不一致。");memory.Write(buffer,0,read);}
                if(actual!=entry.Length)throw new ArgumentException("ZIP內容不完整。");
                var bytes=memory.ToArray();string text;
                try{text=new UTF8Encoding(false,true).GetString(bytes);}catch(DecoderFallbackException){skipped++;continue;}
                if(text.Contains('\0')){skipped++;continue;}
                files.Add(name);var lines=text.Replace("\r\n","\n").Split('\n');
                for(var n=0;n<lines.Length;n++){
                    if(Regex.IsMatch(lines[n],"(?i)(password|passwd|api[_-]?key|client[_-]?secret)\\s*[:=]\\s*[\"'][^\"']{3,}[\"']"))
                        issues.Add(new(Guid.NewGuid(),1,"可能將憑證寫入程式","High","Verified",name,n+1,"命中明文憑證指派規則；值已遮蔽，請由受控原始碼核對。","移至受控Secret管理，移除原始碼中的值，並評估撤換外洩憑證。"));
                    if(Regex.IsMatch(lines[n],@"(?i)eval\s*\(|shell\s*=\s*True|Process\.Start\s*\("))
                        issues.Add(new(Guid.NewGuid(),2,"動態執行邊界需要人工確認","Medium","Inferred",name,n+1,"命中動態執行模式；並未執行或證實可被攻擊。","檢查是否包含不可信輸入、參數綁定及工具allowlist，補上人工判定依據。"));
                }
                var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
                if(bytes.Length>120 && hashes.TryGetValue(hash,out var earlier))issues.Add(new(Guid.NewGuid(),3,"與另一檔案內容完全重複","Low","Verified",name,1,"完整內容SHA256與另一來源檔相同；不在報告重印原始碼。","確認是否與 "+earlier+" 重複維護，保留必要差異或共用單一實作。"));
                else hashes[hash]=name;
            }
        }catch(InvalidDataException){throw new ArgumentException("ZIP無法安全解析；未執行任何來源程式。");}
        var codeFiles=files.Count(f=>new[]{".cs",".razor",".py",".js",".ts",".sql",".ps1",".cpp",".h",".java"}.Contains(Path.GetExtension(f).ToLowerInvariant()));
        var category=issues.Any(x=>x.Severity=="High")?"MustFix":codeFiles==0?"InsufficientInformation":issues.Count>0?"SuggestedImprovement":"PassRecommendation";
        return new("source-inspection/1.0","AI-SQG controlled static reader","1.0",category,"僅規則型靜態初篩，不是真實AI品質審查",files.ToArray(),issues.ToArray(),[
            "尚未啟用真實 AI 分析；架構語意、完整資安與維護性仍須人工審查。",
            "未執行上傳程式、套件還原、建置或測試；工程師測試紀錄未由平台驗證。",
            $"僅讀取列示的UTF-8來源檔；略過{skipped}個非支援或產物檔。"]);
    }
}
