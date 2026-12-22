# AI 输入法研究记录

2026 年 12 月 22 日 · [交互报告](../output/AI输入法调研与产品决策.html) · [20 页 PDF](../output/pdf/AI输入法调研与产品决策.pdf)

报告第 2–10 页按使用任务整理产品，第 11–12 页解释开源实现，第 13–14 页记录下述本机实验，第 15–20 页是产品建议、技术方案与拟议验收题。商业产品的功能、数据处理与体验分别来自公开文档、政策及具名体验资料。五款重点产品没有在同设备同语料下统一实测。未招募用户，未做端到端速度排名。

## 证据在哪里

| 文件 | 内容 |
|---|---|
| [cases.json](cases.json) | 自拟拼音候选和上文、语音专名与普通词、合成器实际朗读的两句话 |
| [results.json](results.json) | `pinyin` 含 30 条逐题排序，`voice` 含 16 条音频在 6 种条件下的输出，`pool` 含公开候选池汇总 |
| [results.csv](results.csv) | 公开池 6,317 组的样本 ID、分组、三种排序下的目标名次及打分耗时。可按 ID 回查上游候选 |
| [probe.py](probe.py) | 本机离线推理、名次比较与汇总脚本。运行时不联网，不调用麦克风 |
| [synthesize.ps1](synthesize.ps1) | 用 Windows SAPI 从题目合成测试音频。报告中已内嵌本次使用的原始 WAV |

### 拼音候选

使用水杉 [sentences-ctx-v1 候选池](https://github.com/metasequoiaime/chinese-ime-lm/tree/0b36d3fcdf524fc3388e7713839ec4530ad1304e/eval/sentences-ctx-v1) 和 [8M 模型](https://huggingface.co/msime/pinyin-ime-keystroke-reranker-8M/tree/ea91fcbc94ab8d801faab250ee02d78ed0de5b77)。该池来自政务文本及 KdConv、CrossWOZ、RiSAWOZ 等对话，使用 MSIME `e6b494be61` 与 `dict-v2.0.41` 预先录制。引擎原序直接取自公开文件。本机未重跑候选生成。

- `engine`、`blank`、`context` 分别表示原序、同一模型无上文、同一模型有上文则使用上文时的目标名次。序号从 1 开始。`has_context=1` 表示有上文。分句全拼和三种词语输入分开统计。词语只取前 9 个不同的等长候选，至少 2 个。入池的目标均已在候选中，首选命中率只衡量排序。部分词在不同输入方式下重复出现，6,317 是候选组数。
- 依据[上游计分逻辑](https://github.com/metasequoiaime/chinese-ime-lm/blob/0b36d3fcdf524fc3388e7713839ec4530ad1304e/neural/choice/score_ort.py)处理窗口和打分。按最长候选预留字符，超长上文按 16 字步长截断，实际编码至多 64 字。候选共享相同前缀，分数相同时保留引擎原序。
- 原序首选正确 4,286 组，无上文 4,863 组，有上文则使用上文 5,635 组。后者与原序相比改对 1,532 组、改错 183 组。与同模型无上文相比改对 877 组、改错 105 组。两组差值回答的问题不同。
- 有上文的 5,468 组在本机命中 4,930 组，[模型卡](https://github.com/metasequoiaime/chinese-ime-lm/blob/0b36d3fcdf524fc3388e7713839ec4530ad1304e/docs/hf/pinyin-ime-keystroke-reranker-8M.md)列出 4,929 组。空上文 849 组均命中 705 组。已核对上文截断、共享前缀、并列取首和模型输入。上游公开逐例表缺这版 8M 模型的选择，尚无法逐条定位有上文组的差异。报告采用本机记录。
- `score_ms` 从打包候选输入张量至一次打分返回，单位毫秒。排除加载、上文编码、前缀树准备、生成候选与界面开销。仅在 5,468 组带上文样本上取中位数与第 95 百分位，空上文的相同候选可复用缓存。单次运行时间受系统负载影响。
- 自拟题有 10 组同拼音的三选一，每个候选各作一次目标，固定首选必得 10/30。加上文得到 23/30。这组题用于解释具体误选，独立于公开池。

### 同音词和语音

`cases.json` 的每行语音题依次是项目词、普通词、工作句、日常句。合成时两句都使用普通词写法，以控制发音。工作句期望写成项目词，日常句保留普通词。每次同时启用八个专名，刻意观察全局热词可能导致的误改。使用 Microsoft Huihui Desktop 普通话合成，语速 0，单声道、16 kHz、16 位 PCM。八对样例与单一合成说话人只用于检验这一机制。

[Zipformer 14M](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23/tree/204ad334e2e683fd295359930cc16fc0432a23ac) 在 CPU 上单线程解码。每次送 100 毫秒，末尾补 0.5 秒静音，使用 `modified_beam_search` 与 4 条活跃路径。对照组 `plain` 关闭热词。`bias`、`bias3`、`bias5` 分别将解码热词权重设为 1.5、3.0、5.0。`post` 和 `strict` 直接处理 `plain` 的结果，调用 [CapsWriter 的音素纠错模块](https://github.com/HaujetZhao/CapsWriter-Offline/blob/84912d5218ee5e51e216c54dc15a1cb0f466eb76/core/client/hotword/hot_phoneme.py)，替换阈值 0.85 和 1.00，相似阈值 0.60，检索上限 10。未启动完整客户端、正则替换或生成式润色。

目标命中检查输出是否包含目标词。整句一致另与 `intended` 逐字比较。在 0.85 阈值下，专名由 0/8 变为 7/8，普通词由 7/8 变为 0/8，整句与对照同为 5/16。下一步需要独立语料、真人录音及项目内也会遇到普通词的样本，验证词典作用域与人工选择能否减少返工。

## 如何重跑

本机为 Windows 版本 10.0.26200、i9-13900HX、PowerShell 7.7.0、Python 3.11.9。下列 PowerShell 片段以本目录为工作目录，使用新的临时目录。准备阶段从 PyPI、Hugging Face 和 GitHub 获取指定依赖、模型、候选与模块。留存上游许可证和声明，正式集成时另核对适用条件。

```powershell
$run = Join-Path ([IO.Path]::GetTempPath()) ("ime-study-" + [guid]::NewGuid().ToString("N"))
$model = Join-Path $run 'model'
$asr = Join-Path $run 'asr'
$audio = Join-Path $run 'samples'
$caps = Join-Path $run 'CapsWriter-Offline'
$hot = Join-Path $caps 'core\client\hotword'
New-Item -ItemType Directory -Path $model,$asr,$audio,$hot -Force | Out-Null
python -m venv (Join-Path $run 'env')
$py = Join-Path $run 'env\Scripts\python.exe'
& $py -m pip install numpy==2.4.6 onnxruntime==1.26.0 sherpa-onnx==2.0.4 sherpa-onnx-core==2.0.4 pypinyin==0.56.0 rapidfuzz==4.0.1

$hub = 'https://huggingface.co'
$raw = 'https://raw.githubusercontent.com'
$lmUrl = "$hub/msime/pinyin-ime-keystroke-reranker-8M/resolve/ea91fcbc94ab8d801faab250ee02d78ed0de5b77"
foreach ($name in 'lm_step.ort','model.json','vocab.json','LICENSE','NOTICE') {
    Invoke-WebRequest "$lmUrl/$name" -OutFile (Join-Path $model $name)
}
$poolUrl = "$raw/metasequoiaime/chinese-ime-lm/0b36d3fcdf524fc3388e7713839ec4530ad1304e/eval/sentences-ctx-v1"
Invoke-WebRequest "$poolUrl/pool.jsonl" -OutFile (Join-Path $model 'pool.jsonl')
$speechUrl = "$hub/csukuangfj/sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23/resolve/204ad334e2e683fd295359930cc16fc0432a23ac"
foreach ($name in 'encoder-epoch-99-avg-1.int8.onnx','decoder-epoch-99-avg-1.int8.onnx','joiner-epoch-99-avg-1.int8.onnx','tokens.txt','README.md') {
    Invoke-WebRequest "$speechUrl/$name" -OutFile (Join-Path $asr $name)
}
$capUrl = "$raw/HaujetZhao/CapsWriter-Offline/84912d5218ee5e51e216c54dc15a1cb0f466eb76"
Invoke-WebRequest "$capUrl/LICENSE" -OutFile (Join-Path $caps 'LICENSE')
foreach ($name in 'algo_phoneme.py','algo_calc.py','rag_fast.py','rag_fast_batch.py','hot_phoneme.py') {
    Invoke-WebRequest "$capUrl/core/client/hotword/$name" -OutFile (Join-Path $hot $name)
}
```

从交互报告取出本次实验实际使用的 16 段 WAV，避免换电脑或语音包引入发音差异。

```powershell
$html = (Resolve-Path -LiteralPath '..\output\AI输入法调研与产品决策.html').Path
$text = Get-Content -Raw -Encoding utf8 -LiteralPath $html
$clips = [regex]::Matches($text, 'data-wave="(v[0-9]{2}-[01]\.wav)">([A-Za-z0-9+/=]+)<')
foreach ($clip in $clips) {
    $path = Join-Path $audio $clip.Groups[1].Value
    [IO.File]::WriteAllBytes($path, [Convert]::FromBase64String($clip.Groups[2].Value))
}
& $py -B .\probe.py $run $caps (Join-Path $run 'observed.json')
Get-ChildItem -LiteralPath $run -Filter 'observed.*'
```

可另用 `.\synthesize.ps1 -OutputDirectory <新的音频目录>` 重新生成语音，需要 Windows 已有 Microsoft Huihui Desktop。比较识别结果请保持同一批原始音频。脚本以新文件方式写入 JSON 和同名 CSV，再测时使用新输出名。

## 关键源码版本

报告将实现说明链接到对应源码行。下表可回到完整快照。

| 项目 | 固定版本 | 研究范围 |
|---|---|---|
| crosswk/SayIt | [fcb014283f](https://github.com/crosswk/SayIt/tree/fcb014283f01648de272c29526b4d69a0070ae07) | 录音会话、识别分流、选区编辑与写入核对 |
| HaujetZhao/CapsWriter-Offline | [84912d5218](https://github.com/HaujetZhao/CapsWriter-Offline/tree/84912d5218ee5e51e216c54dc15a1cb0f466eb76) | 热词筛选、匹配、冲突处理与调用次序 |
| cjpais/Handy | [cbde284ecd](https://github.com/cjpais/Handy/tree/cbde284ecdd9c157a9fea81ee7459b4967f9d840) | 录音协调、空闲卸载、剪贴板恢复 |
| tover0314-w/opentypeless | [389c8dcabb](https://github.com/tover0314-w/opentypeless/tree/389c8dcabb1e581da56313d8cfe5d1f3704c3d96) | 按意图区分任务、取消与词条学习 |
| rime/librime | [d7292702c7](https://github.com/rime/librime/tree/d7292702c7177d080fca037bb372146c5fb4df5b) | 按键、切分、翻译、过滤 |
| rime/weasel | [e019e31f8b](https://github.com/rime/weasel/tree/e019e31f8b38b10c9a32f79285e07ea8eea6b7e5) | TSF 组合文本与服务端提交 |
| 1zumiii/suzu-ime | [6b44666457](https://github.com/1zumiii/suzu-ime/tree/6b4466645773a22564da39f7b258b6d5c36501c4) | 本机推理、缓存与候选特征融合 |
| metasequoiaime/chinese-ime-lm | [0b36d3fcdf](https://github.com/metasequoiaime/chinese-ime-lm/tree/0b36d3fcdf524fc3388e7713839ec4530ad1304e) | 候选来源、入池规则、单步打分约定 |

## 交付核验

- 对照 CSV 的全部 6,317 个唯一 ID 与逐组名次，重新汇总 7 个统计分组及耗时分位数，结果与 JSON 一致。核对页面内嵌的逐条样例、16 个 WAV 和两页实验表。
- Chrome 本地文件模式下测试了 12 款产品切换、4 种拼音筛选、6 种语音策略、原句播放与停止、目录跳转与小屏布局。桌面窗口宽度 1,366 像素，另查 320–1,280 像素的 8 种视口宽度。手机采用浏览器模拟。
- PDF 由同一份 HTML 在 Chrome 中按 A4 输出，核对了 20 个一级书签与对应页码、中文字体、留白和分页。网页版和 PDF 均有 117 个不同的外部链接目标，含 38 个带固定行号的 GitHub 引用。外部材料以查阅当日为准，公开页面后续可能更新。
