# ClipAssist 轻量化方案

状态：第一阶段（构建层）已完成并编译，性能收益未测量；内存主要优化尚未实施，待确认。

## 1. 已完成的改动

| 文件 | 改动 | 验证 |
|---|---|---|
| `Services/ClipboardStorage.cs` | history.json 去掉 `WriteIndented`，减少缩进空白 | 编译通过；收益很小（几 MB 文件下只省空白） |
| `ClipAssist.csproj` | `ConcurrentGarbageCollection=false`，关闭后台并发 GC | 编译通过，`runtimeconfig.json` 已生效；效果未测量 |

测试：改动前后 `tests/ClipAssist.Tests` 共 279 项，改动前运行通过（279 passed, 0 failed）。改动后的完整测试运行还没有确认。

## 2. 测量数据与结论

| 条件 | history.json | 工作集 | 私有内存 | 备注 |
|---|---|---|---|---|
| 原历史，主窗口打开 | 4.55 MB | 225.4 MB | 229.7 MB | 版本未确认 |
| 原历史，状态未知 | 4.55 MB | 200.4 MB | — | 状态未确认 |
| 空历史 `[]`，30 秒后 | 2 B | 140.6 MB | 73.4 MB | 主窗口是否关闭未确认 |

结论（估算）：
- 历史数据约占 60–85 MB 工作集，主要是 `ClipboardEntry` 的文本字符串和对象开销，以及 UI 绑定后的副本。
- 两次原历史测量的条件不同，不能直接比较，需要同条件重测。
- 文件本身（4.5 MB）不是内存主因，磁盘占用也主要由文本本身决定。

## 3. 已分析、待确认的优化项

### 3.1 主窗口“隐藏即销毁、显示即重建”（优先级：高）
- 现状（已更正）：`App.xaml.cs` 中主窗口关闭时只 `Hide()`，窗口对象本身常驻。但 `MainWindow.xaml.cs` 的 `ReleaseHistoryViewWhenHidden()` 已在隐藏后释放历史列表的可视树（列表项容器），作者注释明确选择保留窗口而不销毁重建。因此只剩窗口框架、非列表部分的可视树和资源仍在内存中。
- 方案：隐藏时释放 `MainWindow`，保留 `MainViewModel`（数据不丢）；显示时用已有的 `CreateMainWindow()` 重建。
- 代价：每次打开有短暂延迟；列表滚动位置、控件内临时状态会重置。
- 需要实测确认收益（同条件下私有内存差值）后再决定是否保留。

### 3.2 历史数据的内存结构（优先级：中）
- `ClipboardEntry` 每条带一个 `ObservableCollection<ClipboardTag>` 和事件订阅。改为单个可空引用可省一部分对象。收益有限，且涉及 TagService、两个 ViewModel 和 XAML 绑定，改动面大。
- 单条文本没有长度上限。加上限会改变可见行为（超长复制内容被截断），需要确认。
- `Preview`、`TimeText` 是计算属性，已分析：缓存不会减少常驻内存，只减少 GC 次数，暂不做。

### 3.3 WPF 资源（优先级：中，待分析）
- `Styles/Theme.xaml`（约 53 KB）、`MainWindow.xaml`（约 43 KB）、`FloatingWindow.xaml`（约 25 KB）和 `SettingsWindow.xaml`（约 20 KB）包含大量样式和模板，会在窗口创建时实例化。
- 尚未逐项分析冗余样式，需要先确认哪些是常驻资源。

### 3.4 运行时与发布方式（优先级：中）
- 当前为自包含发布时，安装包会带上 .NET 运行时（几十 MB 磁盘）。改为依赖框架发布可明显减小磁盘占用，但需要用户已安装 .NET 10 运行时。你已说明暂不做安装包，此项保留。
- ReadyToRun、trimming 能减小体积，但 WPF 的 trimming 兼容性需要逐项验证，风险较高，暂不建议。

### 3.5 两个窗口共用的 CollectionView（优先级：低）
- 主窗口和浮窗各自持有一个 CollectionView。合并改动较大，收益未知，暂不做。

## 4. 未完成与风险

- 历史备份：20:58 的 `history.json.orig` 已被覆盖，无法恢复。当前数据已从 `history.json.run-20261129-210504.bak` 恢复，哈希一致。
- 改动后的测试未重新运行；运行中的版本是否包含全部改动未确认。
- 我没有直接访问 `%APPDATA%\ClipAssist`，数据操作依赖用户手动执行或 PowerShell 间接执行。

## 5. 下一步建议

1. 在 PowerShell 里运行测试工程，确认改动后全部通过。
2. 同条件测量：主窗口隐藏、启动后等 30 秒，记录原历史与空历史的私有内存。
3. 根据测量结果决定是否实施 3.1（隐藏即销毁）。
4. 授权后再做 3.3 的资源分析。

## 6. 备份位置

- 原始源码：`E:\ClipAssist-v0.1\ClipAssist_orig_backup`
- 第一阶段前源码：`E:\ClipAssist-v0.1\ClipAssist_stage1_backup`
- 数据备份：`%APPDATA%\ClipAssist\history.json.run-20261129-210504.bak`

全程未修改 git 仓库。
