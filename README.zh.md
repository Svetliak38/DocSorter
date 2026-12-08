# DocSorter（中文）

**版本 0.3.3 beta** · Windows 10/11 x64 · 离线 · [下载](https://github.com/Svetliak38/DocSorter/releases/latest)

Русский: [README.md](README.md) · English: [README.en.md](README.en.md)

离线 Windows 工具：对扫描的 PDF 文档进行识别、分类、重命名，按集装箱所有者分文件夹，
并生成 Excel 登记表。无需联网，文档不上传。

## 0.3.3 新功能

- 操作员确认集装箱号：CSV 以文件 SHA-256 和页码为键；同一路径下文件被替换后，确认不再生效。
- 同一页出现两条不同的确认时不生效，文档保留在待检查状态。
- 报告中显示由谁、何时确认了集装箱号，以及两个原始候选值。
- 集装箱号会在文件名中查找；第一次识别漏掉的小号会以更高分辨率重新识别。

## 功能

- 识别 СМГС（国际铁路运单）、ГУ-27（国内铁路运单）、ГУ-2б（车辆作业完成通知）、
  提单（B/L）、验收单和发票。
- 模式：套件（按客户合并验收单和发票）、单个 PDF、成对（主页 + 背面）、
  按登记表（按集装箱所有者分文件夹）、按文档类型排序。
- 输出：重命名后的 PDF、Реестр.xlsx、manifest.csv、review.csv。
- 原始文件不会被修改。

## 安装

当前版本为 **0.3.3**（测试版）。发布页提供一个压缩包：
`DocSorter-pilot-0.3.3-<构建>-win-x64.zip`。

1. 从[最新发布页](https://github.com/Svetliak38/DocSorter/releases/latest)下载压缩包。
2. 解压到任意目录，例如 `C:\DocSorter`。
3. 运行 `DocSorter.exe`。无需安装 .NET，运行库已包含在内。
4. `rules.yaml` 与 exe 同目录，无需修改；命令行工具在 `cli` 文件夹。

测试版不提供安装程序。0.3.0–0.3.2 作为历史版本保留，文件名不同
（`DocSorter-App-*.zip`、`DocSorter-Setup-*.exe`）——测试请只使用最新发布版。

当前版本：**0.3.3**。旧版本标记为“归档”并保留作历史；完整变更见
[CHANGELOG.md](CHANGELOG.md)。

首次运行时 Windows 可能显示 SmartScreen：更多信息 → 仍要运行。

## 界面语言

在 “语言” 下拉框中可切换俄语、英语、简体中文，选择会被保存。

## 许可证

MIT，但必须保留署名：“Based on DocSorter by Svetliak” 以及
https://github.com/Svetliak38/DocSorter 链接（修改或再分发时）。

## 限制

- Windows 10/11 x64；使用 Windows OCR，需要安装文档语言对应的语言包。
- 每页都会重新渲染为 JPEG 88%，原 PDF 的文本层不会保留。
- 成对模式按“运单原件”标记分割；没有标记时每两页一组，缺少背面时可能错位。
- 运输单据——铁路运单（СМГС、ГУ-27、ГУ-2б）和提单——按关键词和表单字段识别，
  字段精确度需要用真实扫描件校准。
- 集装箱登记表：读取所有工作表，需要“集装箱号”（别名：“КТК 号”“集装箱”）和“所有者”列。
