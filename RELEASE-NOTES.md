# ClipAssist v0.2.3 发布说明 / Release Notes

发布日期 / Release date: 2026-11-27

## 发布内容 / Package Contents

- `ClipAssist-0.2.3-portable-win-x64.zip` — 便携版 / Portable ZIP
- `ClipAssist-0.2.3-win-x64-setup.exe` — 当前用户级安装包 / Per-user installer
- `SHA256SUMS.txt` — 上述文件的 SHA-256 校验值 / SHA-256 checksums

---

## 简体中文

### 本次重点

#### 隐藏系统托盘图标

- 设置窗口「启动」卡片新增“隐藏系统托盘图标”开关，默认关闭；
- 开启后托盘图标隐藏，程序继续在后台运行：剪贴板监听、历史记录、全局快捷键、浮窗唤出和开机启动均不受影响；
- 隐藏状态写入 `settings.json`（`tray.hideIcon`），重启后保持；
- 图标隐藏期间再次运行 `ClipAssist.exe` 会直接唤回主窗口，可作为可靠的找回方式；
- 只有在全局快捷键确实可用时才允许隐藏；没有可用快捷键时开关会回退并提示，避免用户既看不到图标、也无法用快捷键唤出；
- 切换时只改变现有托盘实例的可见性，不重建托盘图标，不会产生重复图标或残留资源；隐藏状态下关闭主窗口不再弹出无法显示的气泡提示。

#### 滚动条视觉与最小滑块长度

- 滚动条轨道改为透明，滑块改为 8px 圆角胶囊，仅悬停、拖动时提高不透明度；常态、悬停、拖动、禁用四种状态在深色和浅色主题下均已适配；
- 滑块长度按可滚动区域比例计算，且**不小于 20 DIP**：历史记录很多时不再缩成一个圆点，内容较少时仍保持较长的比例滑块；
- 滑块位置按“可用行程”换算，滚动到顶部或底部时完整落在轨道内，不溢出、不裁切、不遮挡其他界面；
- 拖动、滚轮、点击轨道翻页、键盘 Home/End 的行为与原生一致；列表虚拟化、数据加载和滚动精度未改变；
- 修复设置窗口「数据」卡片中路径输入框内部出现横向滚动条、把文字挤到框顶的问题；完整路径可通过悬停提示查看。

#### 设置窗口布局

- 设置窗口高度由 520 调整为 680，卡片内容不再被底部按钮栏裁切；
- “隐藏系统托盘图标”放在第一排「启动」卡片内，打开设置即可看到。

#### 代码审查与性能优化

- 未启用搜索或标签筛选时，历史变更只更新计数，不再触发列表全量刷新；筛选生效时仍即时重筛；
- 多选集合同步与存活清理改用哈希集合，选中项较多时由平方级比较降为线性比较；
- “全选”改用列表自身的 `SelectAll()`，500 条历史选中耗时约 86 ms；
- 读取剪贴板文本只打开一次剪贴板对象，每次复制少一次跨进程往返；
- 删除 83 个确认无引用的本地化键与未使用的 `LocalizationService.ResetForTests`；
- 清理构建目录中的历史预览输出与自包含发布残留，源码仓库体积不变。

### 兼容性

- 配置结构（`schemaVersion: 3`）、`history.json`、`tags.json` 均未改变，可直接沿用 0.2.2 的数据；
- 新增的 `tray` 设置为可选字段，旧配置缺少该字段时按“显示图标”处理；
- 非法或损坏的托盘设置会被移除并给出一次提示，其余设置保持不变；
- 快捷键、浮窗、标签、置顶/收藏、多选批量操作、关机清理等既有功能与默认值均未改变。

### 安装与运行

#### 便携版

1. 解压 `ClipAssist-0.2.3-portable-win-x64.zip`；
2. 保持 `ClipAssist.portable` 标记文件与 `ClipAssist.exe` 在同一目录；
3. 运行 `ClipAssist.exe`；
4. 数据默认保存在程序目录的 `Data` 下；目录不可写时回退到 `%LOCALAPPDATA%\ClipAssistPortable`。

#### 安装版

1. 运行 `ClipAssist-0.2.3-win-x64-setup.exe`；
2. 按向导完成安装（当前用户级，无需管理员权限）；
3. 数据保存在 `%APPDATA%\ClipAssist`；
4. 卸载时只清理安装版自己的开机启动项，不触碰便携版数据。

两个包都是 Windows x64 自包含构建，目标机器无需预装 .NET 运行时。

### 验证

- Release 自包含构建：0 警告、0 错误；主程序 FileVersion `0.2.3.0`、ProductVersion `0.2.3`；
- 自动化测试：263 项通过，0 失败；
- 滚动条实测（150% DPI，500 条历史）：滑块 30px（=20 DIP），滚动到 0% / 49.7% / 100% 时位置与内容一致，首尾不越界；20 条时滑块 84px；深色主题与窄窗口结果一致；标签栏横向滚动条在 400 个标签时同样保持 30px；
- 托盘隐藏实测：勾选后图标消失、`hideIcon=true` 落盘、关闭主窗口后进程与快捷键仍可用、重启保持隐藏、取消勾选后图标恢复；无可用快捷键时不隐藏并提示；
- 设置窗口在中文、英文界面下均无裁切，路径框内不再出现滚动条。

### 已知说明

- 托盘图标隐藏后，只能通过全局快捷键或重新运行程序唤回主窗口；这是有意设计，避免图标被误隐藏后无法找回；
- 便携版和安装版共用同一个程序，但数据目录不同，互不影响。

---

## English

### Highlights

#### Hide the tray icon

- A new "Hide tray icon" switch lives in the **Startup** card of Settings and is off by default;
- When enabled, the tray icon disappears while the app keeps running: clipboard monitoring, history, global hotkey, floating-window summon and startup-at-login are unaffected;
- The choice is stored in `settings.json` (`tray.hideIcon`) and survives restarts;
- While the icon is hidden, launching `ClipAssist.exe` again brings the main window back, so the app can always be recovered;
- Hiding is only allowed when a working global hotkey exists; otherwise the switch rolls back with a message, so you can never end up with neither an icon nor a shortcut;
- Toggling only changes the visibility of the existing tray instance - no duplicate icons and no leaked resources. Closing the main window while hidden no longer shows a balloon that cannot be displayed.

#### Scrollbars and minimum thumb length

- The track is now transparent and the thumb is an 8px rounded capsule that only becomes more opaque on hover and drag; normal, hover, drag and disabled states are covered for both light and dark themes;
- Thumb length follows the scrollable ratio but is **never shorter than 20 DIP**, so long histories no longer collapse it into a dot while short lists keep a proportional thumb;
- Thumb position is mapped over the available travel, so it stays fully inside the track at the very top and bottom - no overflow, clipping or overlap;
- Drag, wheel, track paging and Home/End behave exactly as before; list virtualization, loading and scroll precision are unchanged;
- Fixed the horizontal scrollbar that appeared inside the data-path box in Settings and pushed the text to the top; the full path is available as a tooltip.

#### Settings layout

- The Settings window is now 680 high instead of 520, so card content is no longer clipped by the button bar;
- The new switch sits in the first-row **Startup** card, visible as soon as Settings opens.

#### Code review and performance

- With no search or tag filter active, history changes only update counters instead of refreshing the whole list; filtering still re-evaluates immediately;
- Selection sync and pruning now use hash sets, turning quadratic comparisons into linear ones for large selections;
- "Select all" uses the list's own `SelectAll()` - 500 entries in about 86 ms;
- Reading clipboard text opens the clipboard object once instead of twice per copy;
- Removed 83 unreferenced localization keys and the unused `LocalizationService.ResetForTests`;
- Cleaned old preview build outputs and a leftover self-contained publish folder; the tracked repository size is unchanged.

### Compatibility

- The settings schema (`schemaVersion: 3`), `history.json` and `tags.json` are unchanged, so 0.2.2 data keeps working;
- The new `tray` section is optional; configs without it are treated as "icon visible";
- Invalid or corrupted tray settings are dropped with a single notice and everything else is preserved;
- Hotkeys, floating window, tags, pin/favorite, batch actions and shutdown cleanup keep their behavior and defaults.

### Install and run

#### Portable

1. Extract `ClipAssist-0.2.3-portable-win-x64.zip`;
2. Keep `ClipAssist.portable` next to `ClipAssist.exe`;
3. Run `ClipAssist.exe`;
4. Data lives in a `Data` folder beside the executable; if that is not writable it falls back to `%LOCALAPPDATA%\ClipAssistPortable`.

#### Installer

1. Run `ClipAssist-0.2.3-win-x64-setup.exe`;
2. Follow the wizard (per-user, no administrator rights required);
3. Data lives in `%APPDATA%\ClipAssist`;
4. Uninstalling only removes the installer's own startup entry and never touches portable data.

Both packages are self-contained Windows x64 builds; no .NET runtime is required on the target machine.

### Verification

- Self-contained Release build: 0 warnings, 0 errors; executable FileVersion `0.2.3.0`, ProductVersion `0.2.3`;
- Automated tests: 263 passed, 0 failed;
- Scrollbar measurements (150% DPI, 500 entries): thumb 30px (=20 DIP); positions at 0% / 49.7% / 100% match the content and stay inside the track; 20 entries give an 84px thumb; dark theme and narrow windows behave the same; the horizontal tag bar also holds 30px with 400 tags;
- Tray hiding: icon disappears, `hideIcon=true` is written, process and hotkey keep working after closing the main window, the state survives a restart, unchecking restores the icon; with no usable hotkey the icon stays visible with a warning;
- Settings shows no clipping in Chinese or English, and the path box no longer draws a scrollbar.

### Known notes

- Once the tray icon is hidden, use the global hotkey or relaunch the app to bring the main window back. This is intentional so a hidden icon can never strand the app;
- Portable and installed builds share the same executable but use different data folders and do not interfere with each other.