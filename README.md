# HostFollow（跟随主机）— Slay the Spire 2 mod (v0.114.0)

联机辅助 Mod，**主机和客户端都要装**（只有客户端装也能用第 1 项的部分功能）。

**支持系统：Windows、Linux（原生或 Proton）、macOS。** Mod 是纯 .NET DLL，三个系统用同一个文件，Mod 本身不限制不同系统的玩家一起联机。

## 下载与安装（普通玩家看这里）

1. 到 **[Releases 页面](https://github.com/susuyeyu/HostFollow/releases/latest)** 下载 `HostFollow-vX.Y.Z.zip`。
2. 把压缩包里的 `HostFollow` 文件夹整个放进游戏的 `mods` 文件夹（没有就新建）：

   | 系统 | 放到这里 |
   |---|---|
   | Windows | `<游戏目录>\mods\HostFollow\`（Steam 里右键游戏 → 管理 → 浏览本地文件） |
   | Linux | `~/.steam/steam/steamapps/common/Slay the Spire 2/mods/HostFollow/`（**必须是小写 `mods`**；Proton 也一样） |
   | macOS | `<游戏目录>/SlayTheSpire2.app/Contents/MacOS/mods/HostFollow/`（右键 SlayTheSpire2.app →「显示包内容」） |

   文件夹里应有 `HostFollow.dll`、`HostFollow.json`、`HostFollow.BaseLibCompat.dll`（最后一个只在装了 BaseLib 时用来显示设置页面）。

   macOS 也可以在终端里先建好文件夹：
   ```
   mkdir -p "$HOME/Library/Application Support/Steam/steamapps/common/Slay the Spire 2/SlayTheSpire2.app/Contents/MacOS/mods"
   ```
3. 启动游戏，游戏询问是否启用 Mod 时选择启用。
4. 卸载：删除 `mods/HostFollow` 文件夹。

> 订阅创意工坊版本时，三个系统都由 Steam 自动安装。同时装了本地版的话，请删除本地的 `mods/HostFollow`，避免重复。

## 功能

### 1. 跟随主机的 Mod 加载顺序
- 加载顺序在游戏启动时就固定了（`settings.save` → `mod_list`，依赖优先），运行中无法更改。
- 加入主机时，对比主机和本地的加载顺序：
  - 主机也装了 HostFollow：主机会发来**完整的精确顺序**。
  - 主机没装：用原版握手信息（gameplay mods 和其它 mods 两个有序列表）对齐。
- 顺序不同时：自动把 `mod_list` 改成主机顺序并保存，弹窗询问 **重启并重新加入**。
  重启后会自动加入同一个主机（好友加入用 `--hostfollow-join=<steamid>`，大厅邀请用原版 `+connect_lobby`）。
- 如果某个 Mod 声明的依赖关系让这个顺序不可能实现，只在日志里警告，不会反复弹窗。

### 2. 每进一个房间都跟随主机的数据（解决“怪物不一样”）
原版每进一个地图节点都会同步 RNG 和共享遗物袋，但**不会**同步：
- 每一幕预先生成的普通/精英遭遇列表、事件列表、Boss、先古之民（以及已访问计数）
- 问号房的房间类型概率
- 已见过的事件

这些只要有一点不同（比如 Mod 加载顺序不同），就会遇到不同的怪物，之后状态分歧被踢出。
HostFollow 让主机在原版同步屏障里、紧接着 `SyncRngMessage` 之前发送这些数据，客户端收到后直接覆盖本地值，
所以**当前要进入的房间**就已经和主机一致了。

同时（v1.0.4 起）主机还会发送**奖励编号和选择编号**（每个玩家下一个奖励界面/选择的序号，属于原版状态校验的一部分）。
如果客户端因为某些原因多处理或少处理了一个奖励/选择（比如主机用 RitsuLib 调试命令跳房间、秒杀 Boss 后，客户端多弹了一个空奖励界面），
客户端会直接对齐到主机的编号，避免下一场战斗开始时状态分歧。被纠正的内容会打到日志里（搜索 `[HostFollow]`）。

### 3. 设置页面（需要 BaseLib，可选）
装了 [BaseLib](https://steamcommunity.com/sharedfiles/filedetails/?id=3737335127) 时，游戏的 **设置 → 模组配置** 里会出现 “Host Follow（跟随主机）”，可以单独开关：
跟随主机的加载顺序、顺序不同时弹窗提示重启、当主机时发送房间数据、当客户端时采用主机数据、
当主机时发送 Mod 设置、当客户端时提示同步 Mod 设置、记录详细纠正信息。
设置保存在 `<用户数据目录>/mod_configs/HostFollow.cfg`。

不装 BaseLib 也完全正常，所有功能默认开启。实现方式：`HostFollow.dll` 不引用 BaseLib，
只有检测到 BaseLib 已加载时才用反射加载同目录的 `HostFollow.BaseLibCompat.dll` 来注册设置页面；
界面文字由代码直接提供（中文/英文跟随游戏语言），不需要 PCK。

### 4. 兼容修复：宝可梦训练家（PokemonTrainerMod）+ RitsuLib
PokemonTrainerMod 会把主机的开局设置（难度、名人堂等）附在原版“开始游戏”消息末尾发给客户端。
主机同时装了 RitsuLib 时，这段附加代码会被跳过（RitsuLib 修改了发送这条消息的函数，JIT 把原本的打包代码内联进去了），
客户端收不到设置，日志里出现 `The host's settings were missing from the run start`，然后在第一个事件就状态分歧。
HostFollow 检测到这种情况时会替 PokemonTrainerMod 把设置补发出去（**只需要主机装 HostFollow**），日志里会写
`appended the host's settings on its behalf`。没装 PokemonTrainerMod 时这个修复不启用。

### 4b. 兼容修复：RitsuLib 调试命令（秒杀、改血量、加卡等）
RitsuLib 的调试命令收到就立刻执行，敌人回合中也一样。敌人回合在每台电脑上各自播放，
所以在敌人回合用“秒杀全部敌人”之类的命令时，主机和客户端会在不同时刻执行，下一次状态校验就分歧了。
HostFollow（v1.0.5 起）让敌人回合中收到的调试命令**等到玩家回合开始再执行**，双方在同一个时间点生效。
**主机和客户端都要装 v1.0.5** 才有效。在自己的回合用调试命令一直是安全的。

### 5. 同步主机的 Mod 设置（加入时弹窗，可自选）
有人加入时，主机把自己的 Mod 设置文件发给装了 HostFollow（v1.0.3 及以上）的客户端：
- `<用户数据目录>/mod_configs/*.cfg`（使用 BaseLib 设置页面的 Mod，比如宝可梦训练家、Loadout）
- `<用户数据目录>/ModConfig/*.json`（使用「皮皮配置」的 Mod）

不同步的文件：`BaseLib.cfg`（BaseLib 自己的日志窗口、界面布局等个人设置）、`HostFollow.cfg`（本 Mod 的开关），以及 `_` 开头的文件。
客户端的设置和主机不同时，弹窗列出不同的 Mod，选「同步」或「不同步」：
- 同步前把你原来的文件备份到 `<用户数据目录>/hostfollow_backup/<时间>/`，想恢复就把文件拷回去。
- 使用 BaseLib 设置页面的 Mod 会立即重新读取设置；其它 Mod 可能要重启游戏才生效。
- 只同步你也装了的 Mod（本地已有这个设置文件，或文件名就是你装的某个 Mod 的 id）。

`<用户数据目录>`：Windows 是 `%APPDATA%\SlayTheSpire2`，Linux 是 `~/.local/share/SlayTheSpire2`，macOS 是 `~/Library/Application Support/SlayTheSpire2`。

## 限制
- 已经在战斗中分歧的状态无法修复（游戏没有可用的战斗中途状态注入；原版客户端的“中途重连”也是关闭的）。
  HostFollow 做的是在每个房间入口防止分歧发生。
- 地图本身没有同步（地图由种子生成，一般不会不同）。
- 本 Mod `affects_gameplay: false`，不会进入原版的 Mod 一致性检查；自定义网络消息只发给握手中声明装了 HostFollow 的对端。

## 构建
```
dotnet build compat/HostFollow.BaseLibCompat.csproj -c Release
```
会同时编译 `HostFollow.dll` 和可选的 `HostFollow.BaseLibCompat.dll`（BaseLib 引用来自 NuGet 包 `Alchyr.Sts2.BaseLib`，只在编译时使用）。
编译不需要安装游戏：`lib/sts2.dll` 是用 JetBrains Refasmer 从游戏 `sts2.dll` 生成的**引用程序集**（只有公开的类型和方法签名，所有代码都已去掉），
GodotSharp 4.5.1 和 Harmony 2.4.2 来自 NuGet，版本与游戏自带的一致。

在 Windows、Linux、macOS 上都能编译（需要 .NET 9 SDK）。如果本机装了游戏，构建后会自动复制到对应系统的 mods 文件夹：Windows/Linux 是 `<游戏>/mods/HostFollow`，macOS 是 `<游戏>/SlayTheSpire2.app/Contents/MacOS/mods/HostFollow`（默认游戏路径见 `HostFollow.csproj` 的 `Sts2Dir`）。
可以用 `-p:Sts2Dir="..."` 改路径，`-p:DeployToGame=false` 关闭自动复制。

### 游戏更新后重新生成 lib/sts2.dll
```
dotnet tool install -g JetBrains.Refasmer.CliTool
refasmer -p --omit-non-api-members=true -o lib/sts2.dll "<游戏目录>\data_sts2_windows_x86_64\sts2.dll"
```

## 自动发版（CI/CD）
`.github/workflows/release.yml`：
- 推送到 `main` 或提 PR：在 Windows、Linux、macOS 上各编译一遍检查，产物可在 Actions 页面下载。
- 推送 `v` 开头的标签：自动编译、把版本号写进 `HostFollow.json`、打包，并发布 GitHub Release，附带玩家安装包：
  - `HostFollow-vX.Y.Z.zip`（创意工坊上传包不在 Release 里发布，用仓库里的 `workshop_upload` 文件夹自己上传）
- 带 `-` 的标签（如 `v1.1.0-beta.1`）会发布为预发布版。

发一个新版本：
```
git tag v1.0.1
git push origin v1.0.1
```

## 文件
- `src/ModOrderSync.cs` — 加载顺序对比、改写 settings、重启并重新加入
- `src/RoomSync.cs` — 每个房间入口的主机数据同步
- `src/Messages.cs` — 两个自定义网络消息
- `src/Ui.cs` — 用游戏自带弹窗显示文字、对端能力检测
- `src/PokemonBeginRunFix.cs` — PokemonTrainerMod + RitsuLib 兼容修复
- `src/RitsuDebugTimingFix.cs` — RitsuLib 调试命令在敌人回合中延后到玩家回合执行
- `src/ModSettingsSync.cs` — 主机 Mod 设置同步和加入时的弹窗
- `src/Settings.cs` — 开关、设置页面文字、按需加载 BaseLib 附加组件
- `compat/` — BaseLib 设置页面附加组件（`HostFollow.BaseLibCompat.dll`）
- `Directory.Build.props` — 游戏路径（两个项目共用）
