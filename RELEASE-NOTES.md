# ClipAssist v0.2.4 发布说明 / Release Notes

发布日期 / Release date: 2026-11-30

## 发布内容 / Package Contents

- `ClipAssist-0.2.4-portable-win-x64.zip` — 便携版 / Portable ZIP
- `ClipAssist-0.2.4-win-x64-setup.exe` — 当前用户级安装包 / Per-user installer
- `SHA256SUMS.txt` — 上述文件的 SHA-256 校验值 / SHA-256 checksums

---

## 简体中文

### 本次重点

#### 当前剪贴板记录始终置顶

- 外部应用复制的内容和程序内复制的内容，都会立即成为列表第一条；重复复制同一段文本只提升已有记录，不会产生重复项；
- “当前”记录优先于手动置顶显示，但不修改置顶、收藏、标签等业务属性，也不改写 `history.json` 中的业务顺序；
- 主窗口与浮窗实时同步；非文本或无法保存的剪贴板格式会清除当前标记，避免顶部继续显示过期内容；
- 拖动排序会拒绝移动当前记录并给出提示，防止顶部内容与真实剪贴板不一致。

#### 复制反馈与置顶动画

- 双击历史记录即可复制，成功后行尾复制图标在 140ms 内淡入为绿色对勾，约 800ms 后淡出恢复；复制失败不显示成功反馈；
- 非顶部记录复制后，可见行以 220ms 缓出动画平滑移动到第一位，四边边框随行一起移动；新记录以 180ms 淡入加入；已在顶部时只显示对勾、不做无意义位移；
- 动画只作用于已生成容器的 `RenderTransform` / `Opacity`，不改变条目尺寸，不影响虚拟化、滚动、拖动与双窗同步，也没有弹窗或弹跳效果。

#### 条目视觉与悬停删除

- 当前记录使用完整四边描边：四边统一 1.2 DIP、5px 圆角，浅色 `#8CB4DF`、深色 `#6BA6D0`，与左侧标签色条自然共存；
- 主窗口历史行尾新增悬停删除按钮：默认隐藏且不参与命中测试，悬停该行时右侧淡入红色“×”（120ms 过渡），移出淡出；点击立即删除并沿用现有持久化与回滚，不弹确认框；多选模式下自动隐藏。浮窗保持原有布局，不提供行尾删除。

#### 多选操作下拉菜单

- 原“取消置顶 / 取消收藏 / 取消标签”三个按钮合并为“取消”，并新增“添加”（置顶 / 收藏 / 标签）；两个按钮右侧带小箭头，展开时向下、关闭后恢复向右；
- 标签子菜单在菜单打开时列出已有标签，点击直接套用到全部选中项；无标签时显示禁用提示；
- 所有菜单项都复用现有批量逻辑、保存与失败回滚，不新增依赖。

#### 其他界面调整

- 设置窗口默认尺寸改为 720×620 DIP：宽度与主窗口一致，高度以完整显示六张卡片和底栏为准，中英文界面均无截断；
- 浮窗四角改为与主窗口一致的圆角（优先 DWM 合成圆角，不支持时退回 8px 窗口裁剪），无黑边；
- “全选当前 / 取消全选”合并为单个按钮，文字随选择、搜索和标签筛选实时切换。

#### 存储与性能优化

- 超大文本外置存储：超过 256K 字符的记录写入数据目录下的 `blobs\<id>.txt`（UTF-8），`history.json` 只保存开头片段、引用 `textRef` 与原始长度，避免每次保存重写数 MB 文本；
- 列表预览只取前 512 字符并缓存，不再对整段超长文本反复处理；复制、搜索与保存仍使用完整文本；
- 外置记录的搜索按块流式读取文件并缓存关键词结果；浮窗在存在外置记录时对输入加 150ms 防抖；
- `history.json` 直接以 UTF-8 写入中文，体积更小；启动加载后压缩一次大对象堆；
- 关闭并发 GC 与 TieredPGO、只保留英文卫星资源、Release 不输出 PDB；
- 单元测试扩展到 302 项，覆盖外置读写、引用校验、流式搜索、逐字比较、存储迁移与清理。

### 兼容性

- 配置结构仍为 `schemaVersion: 3`，`tags.json` 与 `settings.json` 格式未改变，可直接沿用 0.2.2 / 0.2.3 的数据；
- `history.json` 新增可选的 `textRef` / `textLength` 字段：旧数据没有这些字段时按内联文本读取；普通记录（不超过 256K 字符）仍完整内联，格式与以前一致；
- 外置文件损坏或丢失时，该条记录按空文本处理，复制会提示没有可复制文本，不会把截断片段当作全文；
- 存储目录迁移会一并迁移 `blobs` 文件夹。

### 安装与运行

#### 便携版

1. 解压 `ClipAssist-0.2.4-portable-win-x64.zip`；
2. 保持 `ClipAssist.portable` 标记文件与 `ClipAssist.exe` 在同一目录；
3. 运行 `ClipAssist.exe`；
4. 数据默认保存在程序目录的 `Data` 下；目录不可写时回退到 `%LOCALAPPDATA%\ClipAssistPortable`。

#### 安装版

1. 运行 `ClipAssist-0.2.4-win-x64-setup.exe`；
2. 按向导完成安装（当前用户级，无需管理员权限）；
3. 数据保存在 `%APPDATA%\ClipAssist`；
4. 卸载只移除程序文件与安装版自己的开机启动项，不删除 `%APPDATA%\ClipAssist` 中的配置与历史。

两个包都是 Windows x64 自包含构建，目标机器无需预装 .NET 运行时。

### 验证

- Release 自包含构建：0 警告、0 错误；主程序 FileVersion `0.2.4.0`、ProductVersion `0.2.4`；
- 自动化测试：302 项通过，0 失败；
- UI 实测（Release、150% DPI、隔离数据目录）：
  - 当前记录启动对齐、外部复制、内部复制置顶；复制图片等非文本内容后清除当前标记；
  - 双击复制后行序与剪贴板一致，对勾出现并自动恢复；浅色边框像素 `#8CB4DF`、深色 `#6BA6D0`，四边闭合；
  - 置顶动画实测约 180–220ms 平滑减速，主窗口与浮窗一致；搜索过滤、快速连续复制、顶部重复复制均正常；
  - 多选“取消”三项与“添加”三项（含标签）生效并落盘，箭头方向随菜单开合切换；
  - 设置窗口中英文 × 深浅主题四种组合均为 720×620，内容与底栏无裁切。

### 已知说明

- “当前”标记是运行期状态，不写入磁盘；重启后按真实剪贴板重新对齐；
- 外置存储是 0.2.4 新增能力：若用 0.2.3 及更早版本打开 0.2.4 写出的外置记录，只能看到开头 512 字符，并可能在旧版本再次保存时丢失后半段，因此不建议降级使用；
- 动画在列表虚拟化下只处理已生成的可见容器，滚动到视野外的行不参与动画；
- 托盘图标隐藏、快捷键、浮窗、标签、关机清理等既有功能行为与默认值未改变。

---

## English

### Highlights

#### The current clipboard entry always comes first

- Content copied in other apps and copies made inside ClipAssist immediately become the first row; copying the same text again promotes the existing entry instead of creating a duplicate;
- The current entry is displayed above manually pinned entries, but pin, favorite and tag state are untouched, and the business order stored in `history.json` is never rewritten;
- Main window and floating window stay in sync; non-text clipboard formats clear the current marker so the top row never shows stale content;
- Dragging refuses to move the current entry and shows a hint, keeping the top row consistent with the real clipboard.

#### Copy feedback and reorder animation

- Double-click copies an entry; on success the copy glyph cross-fades to a green check in 140ms and fades back after about 800ms. Failures never show success feedback;
- A non-top entry moves smoothly to first place with a 220ms ease-out animation, border included; new entries fade in over 180ms. When the entry is already on top only the check is shown, with no pointless movement;
- Animations only touch `RenderTransform` / `Opacity` of realized containers: no layout size change, no impact on virtualization, scrolling, dragging or window sync, and no toasts or bouncing.

#### Entry visuals and hover delete

- The current entry uses a complete four-sided 1.2 DIP border with 5px corners - `#8CB4DF` in light mode and `#6BA6D0` in dark - sitting naturally beside the tag color strip;
- Main-window rows gain a hover delete button: hidden and non-hit-testable by default, a red "x" fades in at the right edge on hover (120ms) and fades out on leave; clicking deletes immediately through the existing persistence and rollback path without a confirmation dialog; the button is hidden in multi-select mode. The floating window keeps its layout and has no row delete button.

#### Multi-select dropdown menus

- The old "unpin / unfavorite / clear tag" buttons became a single **Clear** menu, joined by a new **Add** menu (pin / favorite / tag); both show a small arrow that points down while open and right when closed;
- The tag submenu lists existing tags when the menu opens and applies the chosen tag to every selected entry; a disabled hint is shown when no tags exist;
- Every item reuses the existing batch logic, saving and failure rollback; no new dependencies.

#### Other UI changes

- Settings now opens at 720x620 DIP: same width as the main window, tall enough for all six cards and the footer in both Chinese and English;
- The floating window uses the same rounded corners as the main window (DWM where available, 8px window chrome otherwise) with no dark edges;
- "Select all" and "Deselect all" are merged into one button whose label follows selection, search and tag filtering.

#### Storage and performance

- Very large texts are externalized: entries above 256K characters are written to `blobs\<id>.txt` (UTF-8) under the data folder, while `history.json` keeps only the head, a `textRef` and the original length, so saves no longer rewrite megabytes;
- List previews keep only the first 512 characters and cache the result; copy, search and saving still use the full text;
- Searching external entries streams the file in chunks and caches per-keyword results; the floating window debounces typing by 150ms when external entries exist;
- `history.json` writes Chinese as UTF-8, the large object heap is compacted once after startup;
- Concurrent GC and TieredPGO are disabled, only English satellite resources ship, and Release builds omit PDBs;
- The test suite grew to 302 cases covering external storage, reference validation, streaming search, exact comparison, migration and cleanup.

### Compatibility

- The settings schema remains `schemaVersion: 3`; `tags.json` and `settings.json` are unchanged, so 0.2.2 / 0.2.3 data keeps working;
- `history.json` gains optional `textRef` / `textLength` fields: older data without them is read as inline text, and ordinary entries (up to 256K characters) stay fully inline exactly as before;
- If an external file is corrupted or missing, that entry behaves as empty text and copying reports that there is nothing to copy - a truncated fragment is never presented as the full text;
- Moving the data directory also moves the `blobs` folder.

### Install and run

#### Portable

1. Extract `ClipAssist-0.2.4-portable-win-x64.zip`;
2. Keep `ClipAssist.portable` next to `ClipAssist.exe`;
3. Run `ClipAssist.exe`;
4. Data lives in a `Data` folder beside the executable; if that is not writable it falls back to `%LOCALAPPDATA%\ClipAssistPortable`.

#### Installer

1. Run `ClipAssist-0.2.4-win-x64-setup.exe`;
2. Follow the wizard (per-user, no administrator rights required);
3. Data lives in `%APPDATA%\ClipAssist`;
4. Uninstalling removes program files and the installer's own startup entry only; configuration and history in `%APPDATA%\ClipAssist` are kept.

Both packages are self-contained Windows x64 builds; no .NET runtime is required on the target machine.

### Verification

- Self-contained Release build: 0 warnings, 0 errors; executable FileVersion `0.2.4.0`, ProductVersion `0.2.4`;
- Automated tests: 302 passed, 0 failed;
- UI checks (Release, 150% DPI, isolated data folders):
  - the current entry is aligned on startup, after external copies and after in-app copies; copying an image clears the marker;
  - double-click copies, reorders and shows the check that later restores; border pixels are `#8CB4DF` (light) and `#6BA6D0` (dark) on all four sides;
  - the reorder animation runs about 180-220ms with ease-out in both windows; search filtering, rapid repeated copies and copying the top entry all behave correctly;
  - all three Clear items and all three Add items (including tags) take effect and persist, and the arrow follows menu state;
  - Settings measures 720x620 in Chinese and English, light and dark, with nothing clipped.

### Known notes

- The current marker is runtime state and is not persisted; after a restart it re-aligns with the real clipboard;
- External storage is new in 0.2.4: opening 0.2.4 data with 0.2.3 or older shows only the first 512 characters of externalized entries and may drop the rest if that older build saves again, so downgrading is not recommended;
- With list virtualization, animations only apply to realized visible containers; rows outside the viewport do not animate;
- Tray hiding, hotkeys, the floating window, tags and shutdown cleanup keep their existing behavior and defaults.