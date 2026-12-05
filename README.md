# HostFollow（跟随主机）— Slay the Spire 2 mod (v0.114.0)

联机辅助 Mod，**主机和客户端都要装**（只有客户端装也能用第 1 项的部分功能）。

## 下载与安装（普通玩家看这里）

1. 下载 **[HostFollow-v1.0.0.zip](https://github.com/susuyeyu/HostFollow/raw/main/release/HostFollow-v1.0.0.zip)**。
2. 打开游戏目录：在 Steam 库里右键 Slay the Spire 2 → 管理 → 浏览本地文件。
3. 没有 `mods` 文件夹就新建一个，然后把压缩包里的 `HostFollow` 文件夹整个放进去：
   ```
   Slay the Spire 2\mods\HostFollow\HostFollow.dll
   Slay the Spire 2\mods\HostFollow\HostFollow.json
   ```
4. 启动游戏，游戏询问是否启用 Mod 时选择启用。
5. 卸载：删除 `mods\HostFollow` 文件夹。

> 如果同时订阅了创意工坊版本，请删除本地的 `mods\HostFollow`，避免重复。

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
所以**当前要进入的房间**就已经和主机一致了。被纠正的内容会打到日志里（搜索 `[HostFollow]`）。

## 限制
- 已经在战斗中分歧的状态无法修复（游戏没有可用的战斗中途状态注入；原版客户端的“中途重连”也是关闭的）。
  HostFollow 做的是在每个房间入口防止分歧发生。
- 地图本身没有同步（地图由种子生成，一般不会不同）。
- 本 Mod `affects_gameplay: false`，不会进入原版的 Mod 一致性检查；自定义网络消息只发给握手中声明装了 HostFollow 的对端。

## 构建
```
dotnet build -c Release
```
默认游戏路径在 `HostFollow.csproj` 的 `Sts2Dir`，构建后会自动复制到 `<游戏>\mods\HostFollow`。
可以用 `-p:Sts2Dir="..."` 改路径，`-p:DeployToGame=false` 关闭自动复制。

## 文件
- `src/ModOrderSync.cs` — 加载顺序对比、改写 settings、重启并重新加入
- `src/RoomSync.cs` — 每个房间入口的主机数据同步
- `src/Messages.cs` — 两个自定义网络消息
- `src/Ui.cs` — 用游戏自带弹窗显示文字、对端能力检测
