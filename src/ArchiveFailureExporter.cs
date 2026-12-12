using ClosedXML.Excel;

namespace 文件整理助手;

/// <summary>
/// 将本次 EXE 运行期间记录的解压失败项导出为 XLSX。
/// </summary>
public sealed class ArchiveFailureExporter
{
    /// <summary>
    /// 导出解压失败明细。
    /// </summary>
    /// <param name="items">失败项集合。</param>
    /// <param name="filePath">目标 XLSX 文件路径。</param>
    /// <returns>导出任务。</returns>
    public Task ExportAsync(IReadOnlyList<ArchiveFailureExportItem> items, string filePath)
    {
        return Task.Run(() =>
        {
            using var workbook = new XLWorkbook();
            var sheet = workbook.Worksheets.Add("解压失败明细");
            string[] headers =
            [
                "序号",
                "批次",
                "压缩包名称",
                "压缩包完整路径",
                "目标文件夹",
                "失败原因"
            ];

            for (int column = 0; column < headers.Length; column++)
            {
                sheet.Cell(1, column + 1).Value = headers[column];
            }

            int row = 2;
            foreach (var item in items)
            {
                sheet.Cell(row, 1).Value = row - 1;
                sheet.Cell(row, 2).Value = item.BatchLabel ?? "";
                sheet.Cell(row, 3).Value = Path.GetFileName(item.ArchivePath);
                sheet.Cell(row, 4).Value = item.ArchivePath;
                sheet.Cell(row, 5).Value = item.DestinationFolder ?? "";
                sheet.Cell(row, 6).Value = item.Reason;
                row++;
            }

            var header = sheet.Range(1, 1, 1, headers.Length);
            header.Style.Font.Bold = true;
            header.Style.Fill.BackgroundColor = XLColor.FromHtml("#FEF2F2");
            header.Style.Font.FontColor = XLColor.FromHtml("#991B1B");
            sheet.SheetView.FreezeRows(1);
            sheet.Column(1).Width = 8;
            sheet.Column(2).Width = 20;
            sheet.Column(3).Width = 36;
            sheet.Column(4).Width = 72;
            sheet.Column(5).Width = 72;
            sheet.Column(6).Width = 56;
            sheet.Column(4).Style.Alignment.WrapText = true;
            sheet.Column(5).Style.Alignment.WrapText = true;
            sheet.Column(6).Style.Alignment.WrapText = true;
            sheet.RangeUsed()?.SetAutoFilter();
            workbook.SaveAs(filePath);
        });
    }
}
