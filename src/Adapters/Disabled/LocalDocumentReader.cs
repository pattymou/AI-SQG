using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using AI.SQG.Adapters.Abstractions;
namespace AI.SQG.Adapters.Disabled;

// Local data parsing only. No macros, links, JavaScript, OCR, model calls or source execution.
public sealed class LocalDocumentReader : IDocumentReader
{
    public DocumentReading Read(string extension,byte[] bytes)
    {
        const string tool="LocalDocumentReader / PdfPig";
        try {
            if(bytes.Length is 0 or >5*1024*1024)throw new InvalidDataException();
            string text;var unknown=new List<string>();
            switch(extension.ToLowerInvariant()) {
                case ".txt":case ".md":case ".mmd":
                    text=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
                    if(text.Contains('\0'))throw new InvalidDataException();
                    break;
                case ".docx":
                    using(var zip=new ZipArchive(new MemoryStream(bytes),ZipArchiveMode.Read)) {
                        if(zip.Entries.Count>1000 || zip.Entries.Sum(e=>e.Length)>30*1024*1024)throw new InvalidDataException();
                        var entry=zip.GetEntry("word/document.xml")??throw new InvalidDataException();
                        if(entry.Length>4*1024*1024)throw new InvalidDataException();
                        using var stream=entry.Open();using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=4*1024*1024});
                        var xml=XDocument.Load(reader);XNamespace w="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                        text=string.Join('\n',xml.Descendants(w+"p").Select(p=>string.Concat(p.Descendants(w+"t").Select(t=>t.Value))));
                        if(xml.Descendants().Any(e=>e.Name.LocalName is "drawing" or "pict" or "object"))unknown.Add("Word內嵌圖片、圖形、物件與流程連線未辨識，需人工說明。");
                        unknown.Add("僅擷取正文與表格文字；頁首頁尾、修訂、註解及外部連結未納入。");
                    }
                    break;
                case ".pdf":
                    using(var pdf=PdfDocument.Open(bytes)) {
                        if(pdf.NumberOfPages>100)throw new InvalidDataException();
                        var pages=new List<string>();var until=DateTime.UtcNow.AddSeconds(10);
                        foreach(var page in pdf.GetPages()) {
                            if(DateTime.UtcNow>until)throw new InvalidDataException();
                            var content=ContentOrderTextExtractor.GetText(page);
                            pages.Add($"[第{page.Number}頁]\n{content}");
                            if(string.IsNullOrWhiteSpace(content))unknown.Add($"第{page.Number}頁沒有可擷取文字，可能為掃描頁。");
                            if(page.NumberOfImages>0)unknown.Add($"第{page.Number}頁含圖片，圖片內容未辨識。");
                            if(pages.Sum(x=>x.Length)>100000)throw new InvalidDataException();
                        }
                        text=string.Join('\n',pages);
                        unknown.Add("僅擷取文字層，不推論流程圖的箭頭、版面、圖形或圖像語意。");
                    }
                    break;
                default:return new("NeedsHuman","",["沒有核准的視覺AI／OCR；圖片、SVG與掃描流程圖內容需人工轉述並確認。"],tool,"1.0 / 0.1.16");
            }
            if(text.Length>100000)throw new InvalidDataException();
            var actual=extension==".pdf"?System.Text.RegularExpressions.Regex.Replace(text,@"\[第\d+頁\]","").Trim():text.Trim();
            if(actual.Length==0)return new("NeedsHuman","",unknown.Append("未取得可用正文，需人工確認或重新上傳文字型文件。").ToArray(),tool,"1.0 / 0.1.16");
            var requiresHuman=unknown.Any(x=>x.Contains("沒有可擷取") || x.Contains("含圖片") || x.Contains("內嵌圖片"));
            return new(requiresHuman?"NeedsHuman":"ReadSuccess",text,unknown.ToArray(),tool,"1.0 / 0.1.16");
        }catch(Exception e)when(e is not OutOfMemoryException && e is not StackOverflowException) {
            return new("ReadFailed","",["文件無法安全讀取，可能損壞、加密、編碼不支援或超過處理上限；請重傳或人工說明，不視為已分析。"],tool,"1.0 / 0.1.16");
        }
    }
}
