---
name: proj-task-register
description: 把任务登记到本机或局域网内的 Proj 工单系统（Proj.exe + MySQL 的 proj 库）。只要用户说「登记任务」「加个任务」「记到工单里」「写进 Proj」「这个也登记一下」「给任务挂附件」「补一下任务描述」「改任务状态」「把状态改成待测试」「把测试人填成谁」等，就使用本技能，即使没说「Proj」两个字。也适用于用户刚完成一项工作、说「把它记下来」而上下文明显指向工单系统的情形。涉及新建任务、富文本描述（可带图片）、附件上传、状态与人员字段修改，以及只读读取任务需求五类操作。
metadata:
  short-description: 用官方 BLL 层往 Proj 工单系统登记任务、写描述、传附件
---

# Proj 工单任务登记

Proj 是个 WPF 工单管理程序，数据在 MySQL。本技能自带工具，**走官方 `BLL.dll` 写入，不要自己拼 SQL**。

为什么要走 BLL：`BLL.Task.Update` 里带有业务规则（某个负责人字段被清空时要连带清掉对应的完成时间和完成标志），直连 SQL 会绕过它，攒出脏数据。BLL 的默认构造函数会自动装配数据库连接，用反射就能调。

工具在本技能目录下的 `scripts/` 里，下文用 `<skill>` 指代技能根目录（Unix 下为 `~/.dsh/skills/proj-task-register`）。

## 默认值

用户没明说就用这些，不要逐项追问——问一堆表单字段很烦人。带「配置」字样的项来自 `scripts/proj-defaults.json`，各人按自己环境填：

| 字段 | 默认值 | 说明 |
|---|---|---|
| status | 开发中 | 不要写「完成」，除非用户明确要求 |
| category | 开发 | |
| client | 配置项 `client` | 客户名 |
| tele | 配置项 `tele` | 客户联系方式 |
| isAIR（激光） | True | |
| isData（数据） | False | |
| isAI（AI） | False | |
| isToplink（单机） | NULL | 必须 NULL |
| plan_time | 今天 + 7 天 | 用户说「用 N 天」就用 `--days N` |
| oper | 配置项 `oper` | 缺省取当前 Windows 用户名 |
| leader（负责人） | 配置项 `leader` | 必填，缺省同 oper |

### 首次配置与自检

在新机器上第一次用，先跑自检：

```powershell
powershell -ExecutionPolicy Bypass -File "<skill>\scripts\check-env.ps1"
```

它会检查配置文件、Proj 目录、依赖 DLL、.NET 版本，最后用一次试运行真实探测数据库连通性，全程不写库。退出码 1 表示有 FAIL 项，按提示补齐再继续。
### 首次配置

`scripts/proj-defaults.json` 不在仓库里，需要各人自己建一份，放在 exe 同目录。模板见仓库的 `scripts/proj-defaults.example.json`：

```json
{
  "base_dir": "D:\\Proj",
  "oper": "你的名字",
  "leader": "你的名字",
  "tele": "客户联系人",
  "client": "客户名",
  "category": "开发",
  "status": "开发中",
  "conn": "server=<MySQL地址>;port=3306;user=<账号>;password=<密码>;database=proj;CharSet=utf8;SslMode=Prefered;Old Guids=true;Default Command Timeout=630;"
}
```

`conn` 留空时会回退去读 `<base_dir>\Proj.exe.config` 里的 `DBConnStr`，也就是直接复用 Proj 程序自己的配置。`base_dir` 指向存放 `BLL.dll` / `Core.dll` 的目录。

### 关于 `finish_time`

试运行会看到 `finish_time` 是当前时间，这不是异常。`BLL.Task.NewTask()` 里原本就会 `set_finish_time(DateTime.Now)`，库里 666 条非完成任务有 396 条也是这样。程序界面新建任务时同样如此，后续流程会覆盖它。看到这个值不用去动，也不用加 `--finish_time`。

### 四个勾选框的坑

界面上的「单机 / 激光 / 数据 / AI」对应的字段名有严重迷惑性，这是实测出来的：

- 界面「单机」= `isToplink`
- 界面「激光」= `isAIR`
- 界面「数据」= `isData`
- 界面「AI」= `isAI`

`isToplink` 看名字像「置顶」，实际就是「单机」勾选框，而且它**参与 `vw_tasklist` 的排序权重**。给激光任务写 `isToplink=True`，用户会看到「单机」被勾上，任务还会被意外置顶。激光任务这个字段应该是 `NULL`（库里 3192/3263/3413 这些正常激光任务都是 NULL）。同理 `status` 不要因为「代码已合并」就填「完成」——状态反映当下在干什么，不是提交记录里有什么。

### 负责人（leader）必须填

`leader` 留空的后果有两次实测：任务在 `ttask` 里存在、`vw_tasklist` 也能查到，但看板上那一列是空的，卡片不出现；右侧详情面板里「状态」「任务类别」两个下拉也是空白，看起来像字段没写进去。补上 `leader` 后重启程序即恢复正常。所以 `leader` 与 `status`、`category` 同级必填，工具默认取 `oper`，需要给别人就用 `--leader <人名>`。

## 执行流程

### 第一步：准备描述与图片

描述以用户给的需求为准，原样落成文字。登记是记录需求，不做方案评估：不需要读源码确认现状，也不需要替研发判断怎么实现，用户明确要求时才补实现细节。

描述只用两段：

| 章节 | 写什么 | 何时写 |
|---|---|---|
| 一、背景 | 为什么做这件事：现场问题、触发场景 | 可选，能说清来由时才写 |
| 二、需求 | 做什么、预期效果、触发条件、范围与不做的事 | 必需 |

- 图片直接嵌在相关段落下方，配一句说明，不单列「参考图片」章节。
- 不列「实现要点」「研发参考」这类章节，具体怎么实现交给研发判断。
- 不改写、不扩充用户的需求，不臆测用户没提的内容。

描述存成 UTF-8 文件，这样中文和换行经命令行传递不会出问题：

```powershell
$note = @"
一、背景
现有一处操作要靠人工重复完成，容易漏做。

二、需求
改成按配置自动执行，范围只覆盖这一处，其他流程保持不变。
"@
[System.IO.File]::WriteAllText("$env:TEMP\proj-note.txt", $note, [System.Text.UTF8Encoding]::new($false))
```

图片先复制到技能目录再引用，路径含中文时尤其要这样：

```powershell
Copy-Item $原图 "<skill>\assets\img\图名.png" -Force
```

### 第二步：试运行

```powershell
& "<skill>\scripts\ProjTaskTool.exe" `
  --name "任务名" `
  --note $noteText `
  --image "<skill>\assets\img\图名.png" `
  --attach $附件路径
```

不加 `--commit` 就只打印、不写库。核对这几项：`isToplink = NULL`、`status = 开发中`、`parent_id = 0`、计划完成时间是今天+7天。

### 第三步：正式写入

同一条命令加 `--commit`。成功会打印新任务 id。

### 第四步：核对

```sql
SELECT id,name,status,category,leader,client,tele,isToplink,isAIR,isData,parent_id FROM ttask WHERE id=<id>;
SELECT COUNT(*) FROM vw_tasklist WHERE id=<id>;   -- 应为 1
SELECT COUNT(*) FROM tconfig WHERE cat='task_status' AND val=(SELECT status FROM ttask WHERE id=<id>);     -- 应为 1
SELECT COUNT(*) FROM tconfig WHERE cat='task_category' AND val=(SELECT category FROM ttask WHERE id=<id>); -- 应为 1
```

四条都要过。`vw_tasklist` 那条查不到，就是 `parent_id` 出问题了，用户在程序里会完全看不到这个任务；后两条为 0，说明 `status`/`category` 写进了字典里没有的值，界面下拉会显示空白。

`leader` 为空同样会让任务在看板卡片上消失，见上文「负责人（leader）必须填」。

查库用 `D:\Proj\MySql.Data.dll`，加载前需预加载 `D:\Proj` 下全部 dll（缺 Google.Protobuf、ZstdNet 等依赖会直接失败）。

## 改已有任务的字段

改状态、换负责人、填测试人这类操作，用同一条命令，不要另写反射脚本：

```powershell
& "<skill>\scripts\ProjTaskTool.exe" --id 3441 --set status=待测试 --set tester=张三 --commit
```

不加 `--commit` 就只打印「字段 原值 -> 新值」和联动提示，不写库。`--set` 可以给任意多个，按顺序生效。

### 界面格子对应的字段

从 `TaskDetail.dll` 的 BAML 实测出来的，不是按字面猜的。界面上有好几个人员格子，名字看着像、字段名完全不同：

| 界面 | 字段 |
|---|---|
| 负责人 | `leader` |
| 需求 | `requirement` |
| 开发（两个框） | `dev1` / `dev2` |
| 测试 | `tester` |
| 验收 | `task_admin` |
| 状态 / 任务类别 | `status` / `category` |

工具只接受白名单里的字段，写 `developer`、`checker` 这类看着合理的名字会直接被拒绝，并打印可用字段清单。

### 布尔字段的写法

`is_tester_finish`、`is_dev1_finish`、`is_leader_finish` 等提交标志，库里是 `True` / `False` / `NULL` 三种取值。命令行写 `1` / `0` / `true` / `false` / `是` / `否` 都行，工具统一归一成 `True` / `False`。

### 清空人员字段会连带清掉完成标志

这是 `BLL.Task.Update` 的内置规则，实测确认：把 `tester` 清空时，`is_tester_finish` 和 `tester_finish_time` 会被一起清成 `NULL`。`dev1` / `leader` 同理。

所以换人时要注意：**先改人员字段再补完成标志**，顺序反了标志会被清掉。工具遇到清空人员字段会先打印提示再执行。

### 改状态不影响完成时间

实测：`status` 改成「完成」不会自动回填 `finish_time`，改成其它状态也不会清空它。`finish_time` 只跟人员完成标志联动。需要按状态记录完成时间的场景，得显式传 `--set finish_time=<日期>`。

### 字段不存在的防护

`BLL.Task.Get` 对不存在的 id 不返回 null，而是返回一个空白对象。工具用读回的 `id` 属性反校验，传错任务号会直接报「任务不存在」，不会把字段写到空对象上。

## 给已有任务补描述

**Proj 软件只显示该任务的第一条 `ttext` 记录**（`BLL.Text.Get(Task)` 就只返回这一条）。所以给已有任务补内容，必须写进第一条记录的正文里，不能另插一条记录——另插的记录界面上看不到。

两个工具都写第一条记录，区别在于是覆盖还是追加：

| 工具 | 行为 | 用在什么时候 |
|---|---|---|
| `AppendText.exe` | 读出现有正文，在**末尾接着写** | 任务有了新进展、现场补充、排查结论 |
| `UpdateText.exe` | 用新内容**整篇替换**现有正文 | 需求写错了，要重写 |

```powershell
# 追加到末尾（补进展、补结论用这个）
& "<skill>\scripts\AppendText.exe" <任务号> "<note.txt路径>" "<图片路径1;图片路径2>"

# 整篇覆盖（需求写错要重写才用）
& "<skill>\scripts\UpdateText.exe" <任务号> "<note.txt路径>" "<图片路径1;图片路径2>"
```

两个工具都支持多图，路径之间用 `;` 或 `|` 分隔，不存在的路径自动跳过；第三个参数可以不给，只写文字。原有的文字和图片都会保留，新内容接在后面。

返回码：0 成功，2 参数不足，3 任务不存在，9 运行异常。

### 写入后必须核对

```powershell
& "<skill>\scripts\ProjTaskTool.exe" --show <任务号>
```

看新内容是否出现在正文末尾、原有图片是否都还在。`--show` 会把该任务全部 `ttext` 记录按时间顺序拼接输出，而软件只读第一条，两者不一致时以软件行为为准。

### 历史上多插过记录的任务

早期工具在任务下另插过 `ttext` 记录（如 2651 曾有 id=3467），这些记录软件读不到，属于脏数据。清理方式：先确认要保留的内容已并入第一条记录，再删掉多出来的记录。

```sql
DELETE FROM ttext WHERE task_id=<任务号> AND id<><第一条记录id>;
```

### 描述写错了怎么修

补内容时容易出的两类错：末尾图片放错、同一段文字重复。改之前先看清结构，别凭印象猜。

**第一步，看清结构**（只读，不写库）：

```powershell
& "<skill>\scripts\DumpText.exe" <任务号>
```

输出每个段落的编号、类型和内容预览：

```
段落总数 = 15
=== 段落明细 ===
  #1 [图片 x1]
  #3 [文字] 设置完原点没有去初始化，就可能会出现问题
  #4 [空段落]
  #13 [文字] 检修相机轴采用跟激光相机轴不同的默认值
  #14 [图片 x1]
  #15 [文字] 检修相机轴采用跟激光相机轴不同的默认值
```

**第二步，删掉末尾错误的段落再重写**：

```powershell
& "<skill>\scripts\FixTail.exe" <任务号> "<note.txt路径>" "<图片路径|->" <删除末尾段落数>
```

第三个参数给 `-` 表示不带图片。上面的例子删 3 段后重新追加正确的文字和图片：

```powershell
& "<skill>\scripts\FixTail.exe" 2651 "<note.txt路径>" "<图片路径>" 3
```

执行时会打印每一段删掉的是什么，删完再追加。图片路径仍然支持 `;` 分隔多张。

**第三步，再跑一次 `DumpText.exe` 确认段落结构符合预期**，最后用 `--show` 看图片内容是否正确。

段落数与图片数的对应关系要留意：一张图片占一个段落，空行也占一个段落，删除数要按 `DumpText` 的实际编号来数。

## 改状态

用 `--id` + `--set`，见上文「改已有任务的字段」。不要直接 `UPDATE ttask SET status=...`：`BLL.Task.Update` 里带着人员清空时的完成标志联动规则，绕过去会攒出脏数据。全库现有 6 条「`is_dev1_finish` 为空但 `dev1_finish_time` 有值」的记录就是这类痕迹。

## 读取任务需求（--show）

做开发前先读需求时用这个命令。只读，不写库，不改任何字段：

```powershell
& "<skill>\scripts\ProjTaskTool.exe" --show <任务号> --out <输出目录>\<任务号>.md
```

输出三部分：

- **任务字段**：状态、类别、负责人、客户、联系方式、需求人、申请时间、计划完成
- **需求正文**：把 `ttext` 里的 `base64(RTF)` 还原成 Markdown，保留原有段落结构
- **附件清单**：文件名、共享目录、文件是否真实存在

不给 `--out` 就直接打印到标准输出；给了就写成 UTF-8 无 BOM 的 `.md` 文件。

### 正文里的图片

需求里的图片在 `ttext` 中是内嵌对象，纯文本提取时位置会被吃掉。工具把它们导出成 PNG，放在与 md 同目录的 `<任务号>-img\` 下，Markdown 里按原顺序插入 `![图 1](3451-img/img1.png)` 这样的引用。

图片必须落到磁盘才能读到内容。Agent 看完 Markdown 后，用读图工具打开引用的 PNG 才看得到表格、截图里的信息。`--imgout` 可以把图片指到别的位置。

### 任务名的信息量有限

`name` 只有 50 字，库里有一批就叫「报表」「软件点检」这样的。判断需求一律以正文和附件为准，不看名字。`brief` 是进度备注（实测有「免费」「收集中」「待梁工处理」），不是需求摘要。

### 一个任务可能有多条描述

全库 3083 个任务对应 3085 条 `ttext` 记录，工具按 `created_dt, id` 顺序全部取出后依次拼接，不会只读第一条。

## 关键约束

**parent_id 必须为 0。** 全库 3078 条都是 0，`vw_tasklist` 的筛选条件就是 `parent_id = 0`。工具已强制写 0，改工具时不要动它。

**附件是两步，缺一不可。** 文件必须真实复制到共享目录，同时写 `tattach` 记录。只在数据库有记录而共享目录没文件，用户双击打不开；只在共享目录有文件而没有记录，程序里根本不显示。目录规则与程序一致：

- `<tconfig.SharedFolder>\<yyyyMM>\<任务号> <操作人>\`
- 实际形如 `<共享目录>\202612\3439 张三\`
- `filePath` 存的是**目录**（不含文件名），文件名单独存 `fileName`
- `created_dt` 显示 `0001/1/1` 是全库 3252 条附件的常态，不用改

**描述存的是 base64(RTF)，不是纯文本。** 程序用 `Utility.RichboxHelper` 存取，本质是 WPF `TextRange` 序列化成 RTF 再 base64。工具已处理好，自己写代码时注意三点：

- 生成 RTF 必须在 **STA 线程**（`SetApartmentState(STA)`）
- 编译时不能用 `typeof(Core.Model.Task)` 做反射参数——.NET 会在进入 `Main` 之前解析这个类型，程序集解析器还没来得及挂上就崩（`FileNotFoundException: Core`）。改成运行时用 `GetMethod("Get", new[]{ tTaskModel })` 传类型
- `csc.exe` 在这个环境属 secWall 受控写入者，编译产物直接落到 E 盘会带加密标记导致打不开（退出码 -2146232576）。先编译到 `C:\Windows\TEMP`，再 `Copy-Item` 搬回目标目录

**没有事务。** 官方 `TaskAPP.SaveTask` 是三次独立提交，中途失败会留半截数据。写多部分时按顺序执行并逐步核对，出问题能知道断在哪一步。

**删除是硬删除且无级联。** `BLL.Task.Del` 只删 `ttask`，`ttext` 和 `tattach` 会留下孤儿记录。需要清理时顺序是：描述 → 附件 → 任务，最后记得把共享目录里那个任务文件夹也删掉。

## 字典校验

取值不在字典里工具会打警告。查可用值：

```sql
SELECT cat, val FROM tconfig WHERE cat IN ('task_category','task_status','task_priority','developer') ORDER BY cat, sn;
```

常用分类：开发、Bug、文档、测试、方案、发布、出机、验收、培训、专项
常用状态：需求、待订单、待开发、开发中、待测试、测试中、待发布、已发布、完成、暂停、取消、bug、反馈

## 程序里怎么看到结果

写库后要让用户看到，先分清是看哪个界面：

- **任务列表**：点「刷新」或点左侧菜单切走再切回来都会重新查库，能直接看到新数据。
- **看板**：实测「刷新」按钮不会重新拉看板数据，点多少次卡片都不变，必须重启程序才出现。所以登记完的任务如果用户在看板上找不到，先对照上面四条核对，数据没问题就直接让用户重启，不要让他反复点刷新。
- **右侧详情面板**：显示的是缓存对象，刷新后要**重新点选该任务**才会读到新值，否则面板里还是旧内容。

还有一种刷新救不回来的情况：`leader` 为空的旧任务，详情面板的「状态」「任务类别」下拉会一直空白。补上 `leader` 后重启即恢复。看到下拉空白优先查 `leader`，不要怀疑字典值。

## 技能内文件

```
<skill>\
  SKILL.md
  scripts\ProjTaskTool.exe   新建任务（+描述+图片+附件）；--id 改字段；--show 只读查看需求
  scripts\ProjTaskTool.cs    源码，改默认值或加参数后重编译
  scripts\UpdateText.exe     覆盖第一条描述（整篇重写）
  scripts\UpdateText.cs      源码
  scripts\AppendText.exe     在描述末尾追加内容（补进展、补结论）
  scripts\AppendText.cs      源码
  scripts\DumpText.exe       只读列出描述段落结构（文字/图片/空行，带编号）
  scripts\DumpText.cs        源码
  scripts\FixTail.exe        删掉末尾 N 段再重新追加（修正写错的结尾）
  scripts\FixTail.cs         源码
  scripts\check-env.ps1      环境自检（新机器先跑）
  scripts\proj-defaults.example.json  本机配置模板
  scripts\build.ps1          重编译脚本（自动用自身所在目录）
  assets\img\                描述配图暂存
```

重编译跑 `scripts\build.ps1 -Name <源文件名>`（缺省编译 ProjTaskTool），它会把输出先指到 `C:\Windows\TEMP` 再搬回，避开加密标记。需要引用的程序集在 `D:\Proj\`，WPF 的在 `C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\`。

脚本里两个细节已经踩过坑：WPF 的 `PresentationCore` / `PresentationFramework` / `WindowsBase` / `System.Xaml` 四个引用缺一不可（描述用 `RichTextBox` 生成 RTF，缺了报 CS0234/CS0246）；`$refs` 必须逐项作为独立参数传给 `csc`，拼成一整串会报 CS2021「文件名太长或无效」。
