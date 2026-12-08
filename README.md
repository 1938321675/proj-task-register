# proj-task-register

让 AI Agent 直接往公司 Proj 工单系统登记任务、写富文本描述、挂附件、改状态和人员字段的一套技能。

Proj 是个 WPF 工单程序，数据在 MySQL。手工点界面的流程是：填十几个字段、从下拉里挑状态和分类、把截图贴进描述框、再上传附件。这套技能把整个过程收成一条命令，Agent 读一遍 `SKILL.md` 就知道怎么调。

## 为什么不是直接写 SQL

`BLL.Task.Update` 里带着业务规则：清空某个负责人字段时，对应的人员完成标志和完成时间会被一起清掉。直连 SQL 会绕过这条规则，攒出「人没了但还标着已完成」的脏数据。全库现有的异常记录就是这么来的。

所以工具走官方 `BLL.dll`，用反射调用 `Task.Get` / `Task.Save` / `Task.Update`，不碰 SQL。

## 装之前要有什么

| 前提 | 说明 |
|---|---|
| Proj 程序 | 本机已装，默认在 `D:\Proj`。工具要依赖它的 `BLL.dll` / `Core.dll` / MySQL 驱动 |
| 能连上工单库 | Proj 自己能登录查任务，就说明网络和账号没问题 |
| .NET Framework 4.8 | Windows 自带，一般不用额外装 |
| 写库权限 | 用你自己的账号，不要共用别人的 |

## 安装

### 给 Agent 的一键指令

把下面这段整段发给你的 Agent，它会自己完成剩余步骤：

```
请帮我安装 proj-task-register 技能：
1. 克隆 https://github.com/1938321675/proj-task-register 到 ~/.dsh/skills/proj-task-register
2. 确认本机 D:\Proj\Proj.exe 存在，不存在就停下来问我 Proj 装在哪里
3. 把 scripts/proj-defaults.example.json 复制成 scripts/proj-defaults.json，
   然后问我这几个值：oper（我的名字）、leader（负责人）、tele（客户联系人）、
   client（客户名）、conn（数据库连接串，或直接沿用 D:\Proj\Proj.exe.config 里的 DBConnStr）
4. 填好后先跑 scripts/check-env.ps1 自检，把我 FAIL 的项按提示补齐
5. 自检全部通过后再跑 scripts/ProjTaskTool.exe --name "安装验证" 试运行一次，
   把输出里的 oper / leader / client / tele / status / category 给我核对
6. 试运行成功就说明装好了，不要加 --commit
```

### 手动装

```bash
git clone https://github.com/1938321675/proj-task-register.git ~/.dsh/skills/proj-task-register
cd ~/.dsh/skills/proj-task-register/scripts
cp proj-defaults.example.json proj-defaults.json
# 编辑 proj-defaults.json 填自己的信息
powershell -ExecutionPolicy Bypass -File check-env.ps1   # 自检，缺什么会直接说
./ProjTaskTool.exe --name "安装验证"                       # 试运行，不写库
```

`check-env.ps1` 会逐项检查配置文件、Proj 目录、依赖 DLL、.NET 版本，最后用一次试运行真实探测数据库连通性，全程不写库。有 FAIL 项时退出码为 1，Agent 可以据此判断是否继续。

Windows PowerShell 下路径是 `C:\Users\<你>\.dsh\skills\proj-task-register`。

配置项说明：

| 键 | 作用 | 缺省行为 |
|---|---|---|
| `base_dir` | 放 `BLL.dll` 的目录 | `D:\Proj` |
| `oper` | 操作人，写进每条记录 | 当前 Windows 用户名 |
| `leader` | 负责人。**必填**，留空的看板不显示 | 同 `oper` |
| `tele` / `client` | 客户联系方式与客户名 | 空 |
| `category` / `status` | 默认分类与状态 | 开发 / 开发中 |
| `conn` | MySQL 连接串 | 空则读 `<base_dir>\Proj.exe.config` 的 `DBConnStr` |

`proj-defaults.json` 已写进 `.gitignore`，不会误传。

## 用法

### 新建任务

```bash
ProjTaskTool.exe --name "任务名" --note "描述文字" --attach "D:\说明书.docx"
```

不加 `--commit` 只打印将要写入的字段，不动数据库。核对无误再加。

`--note` 写什么：以用户给的需求为准，原样落成文字。描述只用「一、背景（可选）+ 二、需求（必需）」两段，图片嵌在相关段落下方。登记是记录需求，技能不读源码、不做方案评估，具体实现交给研发判断。

常用参数：

| 参数 | 说明 |
|---|---|
| `--name` | 任务名，必填，超 50 字会截断 |
| `--note` | 描述正文，支持多行 |
| `--image` | 贴进描述的图片，多个用 `;` 分隔 |
| `--attach` | 附件，多个用 `|` 分隔，会复制到共享目录并写记录 |
| `--days N` | 工期天数，决定计划完成时间，默认 7 |
| `--status` / `--category` | 覆盖默认值 |
| `--commit` | 正式写入 |

### 改已有任务

```bash
ProjTaskTool.exe --id 3441 --set status=待测试 --set tester=张三 --commit
```

`--set` 可以给任意多个，按顺序生效，不写 `--commit` 就只预览「原值 -> 新值」。

### 界面格子对应的字段

界面上好几个人员格子名字看着像，字段名完全不同，这是从 `TaskDetail.dll` 的 BAML 里实测出来的：

| 界面 | 字段 |
|---|---|
| 负责人 | `leader` |
| 需求 | `requirement` |
| 开发（两个框） | `dev1` / `dev2` |
| 测试 | `tester` |
| 验收 | `task_admin` |

工具只接受白名单字段，写 `developer`、`checker` 这类看着合理的名字会被拒绝并打印可用清单。

## 实现说明

这几条都是踩出来的，改了工具的话值得先看一眼：

**`parent_id` 必须是 0。** `vw_tasklist` 视图的筛选条件就是 `parent_id = 0`，写成别的值任务在库里存在但程序里完全看不到。工具里写死了。

**`leader` 留空会让任务消失。** 看板按负责人分列，`leader` 为空时卡片不出现，右侧详情面板的「状态」「任务类别」下拉也一直空白，看着像字段没写进去。补上就恢复。

**「单机」勾选框对应 `isToplink`。** 这个名字像「置顶」，实际是「单机」，而且参与看板排序权重。给激光任务写 `True` 会看到「单机」被勾上、任务被意外置顶。激光任务的这个字段应该是 `NULL`。

**描述存的是 base64(RTF)，不是纯文本。** Proj 用 `TextRange` 序列化成 RTF 再 base64。生成 RTF 必须在 STA 线程；编译时不能用 `typeof(Core.Model.Task)` 做反射参数，得运行时用 `GetMethod("Get", new[]{ tTaskModel })` 传类型，否则程序集解析器还没挂上就崩。

**看板的「刷新」按钮不重载卡片。** 实测点多少次都不变，必须重启程序。改完任务后跟人说一句重启，别让人反复点刷新。

**`BLL.Task.Get` 对不存在的 id 返回空白对象而不是 null。** 传错任务号不会报错，反而会拿一个空对象去写。工具里用读回的 `id` 属性反校验。

**改状态不影响 `finish_time`。** 改成「完成」不会回填，改成其它状态也不会清空。它只跟人员完成标志联动。

## 仓库结构

```
SKILL.md                        Agent 读的说明
scripts/ProjTaskTool.exe        新建任务 + 改字段 + 只读查看，主工具
scripts/ProjTaskTool.cs         源码，改完用 build.ps1 重编译
scripts/AppendText.exe          在描述末尾追加内容（补进展、补结论）
scripts/AppendText.cs           源码
scripts/UpdateText.exe          用新内容整篇替换描述
scripts/UpdateText.cs           源码
scripts/DumpText.exe            只读列出描述段落结构，改之前先用它看清现状
scripts/DumpText.cs             源码
scripts/FixTail.exe             删掉末尾 N 段再重新追加，修正写错的结尾
scripts/FixTail.cs              源码
scripts/check-env.ps1           环境自检，安装后先跑这个
scripts/build.ps1               重编译脚本
scripts/proj-defaults.example.json  本机配置模板
evals/evals.json                技能自测用例
```

## 描述只认第一条记录

Proj 软件读描述走 `BLL.Text.Get(Task)`，该方法只返回该任务的**第一条** `ttext` 记录。往任务下另插一条记录，数据在库里但界面上看不到。

因此给已有任务补内容，`AppendText.exe` 的做法是读出现有正文、在末尾接着写、再整体写回同一条记录，原有文字和图片都保留。`ProjTaskTool.exe --show` 会把该任务全部 `ttext` 记录按时间拼接输出，看到的内容可能多于界面，以界面为准。

## 描述写错了怎么修

`DumpText.exe` 打印每个段落的编号、类型和内容预览，看清结构后决定删几段：

```powershell
.\scripts\DumpText.exe 2651
```

`FixTail.exe` 删掉末尾 N 段，再追加新的文字和图片，第三个参数给 `-` 表示不带图片：

```powershell
.\scripts\FixTail.exe 2651 "note.txt" "img.png" 3
```

一张图片占一个段落，空行也占一个段落，删除数按 `DumpText` 的实际编号来数。改完再跑一次 `DumpText.exe` 确认结构。

## 重编译

```powershell
.\scripts\build.ps1 -Name AppendText
```

`-Name` 是源文件名（不含扩展名），缺省编译 `ProjTaskTool`。

脚本会先编译到 `C:\Windows\TEMP` 再复制回来。原因是本机装了透明加密软件，`csc.exe` 属受控写入者，直接编译到受保护目录的 exe 会带加密标记，双击报 "This application could not be started"。同时脚本里 WPF 的四个引用（`PresentationCore` / `PresentationFramework` / `WindowsBase` / `System.Xaml`）缺一不可，`$refs` 必须逐项作为独立参数传给 `csc`，拼成一整串会报 CS2021。

## 不做什么

- 不删任务。删除是硬删除且无级联，`ttext` / `tattach` 会留孤儿记录，需要清理时按 描述 → 附件 → 任务 的顺序手动处理。
- 不改字典。`tconfig` 里的状态、分类、人员清单是全局配置，改它会影响所有人。
- 不碰主工程。这个仓库只操作工单库，不涉及任何生产代码。

## License

MIT