# StarLaunch · WebAssets

Minecraft 启动器（WebView2 宿主）的界面层。**Material You 动态配色**由
[Material Color Utilities](https://github.com/material-foundation/material-color-utilities)
在本地实时计算，材质语言参照 [qqnt-liuli-theme](https://github.com/LilycleHeart/qqnt-liuli-theme)
的「琉璃」风格重写。

包含启动 / 版本 / 下载 / 设置四个页面，全部离线可用。

![启动页（浅色）](preview/home-light.png)

## 文件

| 文件 | 说明 |
| --- | --- |
| `index.html` | 页面结构、内联 SVG 图标、四个视图 |
| `style.css` | 设计令牌、材质层、响应式布局（保留 `.custom-titlebar` 拖拽规则） |
| `theme.js` | 配色引擎：源色 → M3 色板 → CSS 变量，壁纸库轮播与取色缓存 |
| `app.js` | 路由、时钟、实例切换、下载队列、设置项、启动进度 |
| `mcu.js` | Material Color Utilities 0.4.0 的经典脚本打包（勿手改，见下） |
| `tools/build-mcu.mjs` | 重新生成 `mcu.js` |
| `preview/` | 各页面实机截图 |

## 配色是怎么来的

打开页面时 `theme.js` 会做一次完整的 M3 派生：

```
源色 #7c6ce6
  → Hct.fromInt              换到 HCT 色彩空间（色相 / 彩度 / 色调）
  → SchemeTonalSpot(light|dark, contrast)
  → 56 个 MaterialDynamicColors 角色
  → 写入 --m3-* / --brand / --glass-* 等 CSS 变量
```

界面里所有颜色都读变量，`style.css` 中**没有任何硬编码色值**，
换源色 / 换变体 / 切明暗时不需要改样式表。

### 7 种色调变体

设置页可以切换 `tonalSpot`（柔和）、`expressive`（表现）、`vibrant`（鲜艳）、
`content`（内容）、`fidelity`（保真）、`neutral`（中性）、`monochrome`（单色），
都直接对应 MCU 的 `Scheme*` 实现。

### 三个颜色角色

强调色、选中项、主视觉可以各自指定用 `primary` / `secondary` / `tertiary`，
和参考主题的「颜色角色」设置同构。对比度滑杆对应 MCU 构造函数的第三个参数
（`-1` 到 `1`，M3 的对比度级别）。

![设置页](preview/settings-light.png)

## 壁纸库与轮播

壁纸不再从网页里选文件或拖放，而是由宿主扫描一个独立文件夹：

```
<exe 所在目录>\wallpapers
```

如果该目录不可写（例如装在 Program Files），宿主自动退回
`%LOCALAPPDATA%\StarLaunch\wallpapers`。设置页的「打开文件夹」会打开实际使用的目录。

宿主启动后按需扫描该目录，并通过 `/wallpapers/manifest.json` 返回图片清单。
前端拿到清单后：

1. 先预加载目标图片再切换，避免换图时白闪；
2. 用 MCU 的 `QuantizerCelebi` 把像素量化成 64 色，再用 `Score` 打分选源色
   —— **不是平均色**，平均色会把鲜艳的图算成一坨灰；
3. 取色结果按图片 URL 缓存在内存里，随机轮播回到同一张时不重复计算；
4. 自动切换支持「随机 / 顺序」，间隔可选 1 / 5 / 10 / 30 分钟；
   窗口切到后台时暂停，回到前台后按剩余时间继续；
5. 换图只让上层淡入（700ms）：新图叠在上面从 0 到 1，旧图全程不透明当底板，
   淡完再把旧图收掉 —— 两层同时反向过渡的话，中途会透出底色、画面发暗。

图片不再转成 dataURL 写进 `localStorage`，避免大图常驻内存和反复序列化。
设置页的「打开文件夹」「重新扫描」分别对应宿主消息和重新拉取 manifest。

### 过渡为什么会被「掐掉」（改之前先看）

换壁纸的流程是「画新图 → 立刻取色 → 换主题色」，取色几十毫秒就完成。
换色期间 `<html>` 上会挂 `.is-theming`，`css/13-misc.css` 里那段规则会把
**玻璃面、浮层、舞台底色**（`.panel` / `.slab` / `.rail` / `.modal-card` / `.toast` …）
的 `transition-property` 换成颜色属性（带 `!important`），正在跑的壁纸淡入会被
直接取消、跳到终值——看起来就是「切换没有过渡」。所以背景层
（`.backdrop__photo` / `.backdrop__ambient`）和卡片折叠（`.x-card-body`）各自有一条
权重更高的规则把过渡属性拨回来。

这段规则以前是 `html.is-theming *`（含 `::before` / `::after`），等于给整份文档
1600+ 个元素各挂 8 项 `transition-property`：380ms 里每帧整文档重算样式 + 全视口重绘，
切明暗 / 换壁纸 / 点色板都会掉帧。现在只列真的靠 `--glass-rgb` 这类**三元组变量**取色的
容器（它们没法靠变量插值，必须让元素自己过渡），正文颜色和渐变里的 `var(--brand)`
由 `theme.js` 里 `CSS.registerProperty` 注册过的 `<color>` 变量逐帧插值，不依赖这条规则。

**往 `.is-theming` 里加全局 `transition-*` 之前，先想一遍还有哪些动画会在
同一个窗口期里跑。** 更稳妥的做法是给它们单独写一条覆盖规则，别指望
全局规则会「顺便」放过它们。

自定义内容的卡片折叠走 `grid-template-rows: 1fr → 0fr`（不用测高度，
也不触发重排），内容单独淡入淡出：收起时 content 用 linear 150ms 先淡掉、
再让框合上（200ms）；展开时框先动、内容晚 50ms 淡回来。
收起后给 `.x-card-inner` 挂 `inert` + `aria-hidden`，Tab 不会跳进看不见的内容里。

![壁纸取色](preview/wallpaper-colors.png)

## 材质规则

从参考主题移植过来的三条硬规则，缺一条观感就会崩：

1. **唯一材质源**：所有玻璃层都从 `--glass-rgb` / `--glass-a` 派生
   （`--glass`、`--glass-strong`、`--glass-weak`），不写死 `rgba()` 数值；
   因此「材质不透明度」滑杆会同时作用于导航、面板、设置块和列表卡片。
2. **模糊只挂在最外层**：导航栏和浮层保留 `backdrop-filter`；
   大块面板改用半透明底色，减少多个大面积图层同时合成导致的卡顿。
   面板内部的列表行、mini 卡片一律 `transparent`，避免「玻璃叠玻璃」。
3. **中间容器全部打透**，让壁纸和氛围光透出来。

例外是**浮层**（菜单、弹窗、toast）：它们必须不透明。
半透明菜单后面透出列表文字时，实测对比度仍有 1.14:1，logo 和标题会隐约浮在菜单上，
看起来像没擦干净。这里按 Material 3 规范处理 —— menu / dialog 用面层级容器，
只有承载层才是「有模糊的半透明」。

## 极简模式

`theme.js` 把 `state.minimal` 写成 `<html data-minimal="on|off">`，剩下全交给
`css/18-minimal.css`：

| 收掉 | 结果 |
| --- | --- |
| 主视觉（吉祥物 / 光斑）、格言、版本标签 | 主页头部变成「问候 + 时间 + 一排图标按钮」 |
| 公告面板、本周游戏面板 | 主页只剩当前实例与账户，内容垂直居中 |
| 导航文字标签 | 侧栏从 80px 收到 56px，只剩图标（`aria-label` 在 `index.html` 里补了） |
| 快捷操作的文字 | 变成 32×32 的图标按钮，`title` / `aria-label` 保留 |

三个入口等价：设置 → 外观 → 极简模式、标题栏上的「布局」按钮、`Ctrl+Shift+M`。
状态跟着 `starlaunch.theme.v4` 落盘，「恢复默认」会把它一起还原。

它**不碰颜色、材质和动效**，所以和「性能模式」是两件事，可以同时开：
性能模式省 GPU（关模糊 / 泛光 / 背景动画），极简模式省视线（收装饰 / 收面板）。
被收掉的节点仍然在 DOM 里，切回来立刻恢复 —— 加新的主页装饰时，
记得在 `18-minimal.css` 里想一下「极简模式下它该不该出现」。

## 宿主桥接

标题栏继续沿用 `.custom-titlebar`（整条 `app-region: drag`，按钮 `no-drag`），
点最小化 / 最大化 / 关闭时按顺序尝试：

```js
window.starLaunch.window.minimize()                       // 1. 注入的宿主 API
window.chrome.webview.postMessage({ type: 'window-control', action })  // 2. WebView2
new CustomEvent('starlaunch:window-control', { detail: { action } })   // 3. DOM 事件
```

`MainWindow.xaml.cs` 已开启 `IsNonClientRegionSupportEnabled`，监听 `window-control`
消息，并额外处理 `open-wallpapers`（打开壁纸目录）。网页端不用改就能用。

权限相关的两条消息：`restart-as-admin` / `restart-as-user`（设置 → 窗口 →「运行权限」）。
exe 清单是 `asInvoker`，默认普通权限；宿主收到前者会用 `ShellExecuteEx` 的 `runas`
弹一次 UAC，同意后新实例接管、旧窗口关掉。

## 关于 mcu.js

`mcu.js` 不是手写的，是 `tools/build-mcu.mjs` 从 jsDelivr 的 Rollup 产物改写的：

**为什么不用 `<script type="module">`**：直接用浏览器打开 `index.html` 时是 `file://`，
ESM 会被 CORS 拦下来，界面直接白屏。所以把它转成经典脚本，
挂在 `window.MaterialColorUtilities` 上。

需要升级版本时：

```bash
node tools/build-mcu.mjs
```

脚本会下载、改写尾部 `export {…}`、套一层 IIFE 并写出 `mcu.js`。
文件里保留了 Apache-2.0 许可头和来源地址。

## 性能

- 大块面板不再实时 `backdrop-filter`，改用更实的半透明底色；
  只有导航栏和最外层浮层保留模糊，减少同时合成的大面积图层；
- 移除了全屏遮罩层和噪点层，切换页面时不再整屏重绘；
- 滑杆输入合并到 `requestAnimationFrame`，且玻璃 / 模糊 / 泛光只更新材质变量，
  不重算 56 个 M3 颜色角色；松手时才写一次 `localStorage`；
  **源色取色器（`type=color`）也走这条合并路径**，拖动色环不会每个事件重算一次色板；
- 色板条、源色圆点、变体 chip 只在源色 / 变体 / 明暗 / 角色变化时重建；
- 壁纸取色结果按 URL 缓存，轮播前预加载下一张，换图用双图层交叉淡入；
- 切换页面时主要区块按 DOM 顺序以 40ms 递增延迟浮入，单个动画 460ms；
- 「设置 → 性能模式」一次性关掉模糊、泛光和背景动画，并改用不透明底色；
- 「极简模式」（`css/18-minimal.css`）把主页的主视觉、公告、周报和导航文字收掉：
  既少了视线干扰，也少了几块合成层和两个长列表（壁纸与氛围光仍然保留）；
- 窗口切到后台 **或鼠标键盘 10 秒没有输入** 时挂 `.is-idle` 暂停装饰动画
  （氛围光一直在漂移，玻璃层就得每帧重新采样背景，这是最常驻的一笔合成开销）；
- 启动日志只 append 新增的那几行、超出 300 行从头部删节点，落盘节流到 1 秒，
  面板收着时连 DOM 都不碰（以前每帧整块重画 300 行 + 同步写一次 localStorage）；
- 下载队列按 `job.id` 复用节点：任务增删 / 状态变化才重建那一行，
  进度只改文字和 `width`，`.queue-bar i` 的过渡终于能播完；
  `download-state` 的绘制合并到下一帧，下载源按钮的节点表也只查一次；
- Mod / 光影 / 材质包的搜索改成 `row.hidden`（不重建列表、不重新请求图标），
  图标按「进入视野才取」加载（IntersectionObserver，上下各留 240px），
  宿主不用为一个 200 个 Mod 的实例一次性解压 200 个 jar；
- 拖选和主视觉视差缓存盒模型：拖动时的行表 / 下标表 / 内容区位置只在按下时量一次，
  `mousemove` 的处理合并到 `requestAnimationFrame`，不再每次移动都强制同步布局；
- 遵循 `prefers-reduced-motion`。

## 数据位置

- `app.js` 的 `INSTANCES`：主页实例浮层、版本列表、详情面板的唯一数据源；
- `app.js` 的 `DOWNLOADS`：下载中心全部分类；
- 外观设置 `starlaunch.theme.v4`，界面偏好 `starlaunch.ui.v3`，
  启动参数 `starlaunch.launch.v3`；
- 壁纸只在宿主的 `wallpapers` 目录中（exe 同级，不可写时退回
  `%LOCALAPPDATA%\StarLaunch\wallpapers`），网页端不保存图片数据，
  只保存当前图片名和轮播设置。

## 版本设置浮层

版本详情里的「实例设置」会打开一个 PCL 式的六栏浮层（`js/19-instance.js` +
`css/16-instance.css`）：概览 / 设置 / Mod 管理 / 光影 / 材质包 / 导出。它和确认框一样是网页自绘的
`.iset` 层，不新开原生窗口；左栏切分组、右侧内容独立滚动，导出按钮常驻底部。

- 设置按「只存改过的字段」落到 `.minecraft\versions\<版本名>\StarLaunch.instance.json`，
  文件里没有的项跟随设置页里的全局启动配置（内存、Java、JVM 参数、隔离、窗口标题……）；
- 宿主用 `save-instance-settings` / `reset-instance-settings` / `export-instance`
  三条消息负责写盘和打包，字段表和接口约定见仓库根目录 `README.md`；
- Mod / 光影 / 材质包三页共用一套渲染（`ASSET_KINDS` 表 + `renderAsset()`）：
  点一行选中（可多选），按住左键上下拖可以连选，底部浮出操作栏做启用 / 禁用 /
  删除 / 取消选择；启用禁用走 `instance-asset`（改后缀 `.disabled`，一次可以带
  一批文件名），删除丢回收站，打开目录走 `open-asset-dir`（目录不存在时宿主会先建出来）；
- 浏览器预览里没有宿主，改为写 `starlaunch.instance.v1`，交互完全一致；
- 打开时给 `.app` 加 `inert`，Tab 不会跑到浮层后面；Esc 关浮层（下拉开着时先关下拉）。

## 预览

| 浅色 | 深色 |
| --- | --- |
| ![浅色](preview/home-light.png) | ![深色](preview/home-dark.png) |

| 版本 | 下载 |
| --- | --- |
| ![版本](preview/versions-light.png) | ![下载](preview/download-light.png) |

![实例浮层](preview/instance-picker-dark.png)
![启动进度](preview/launch-modal.png)

## 已知取舍

- 壁纸取色依赖 Canvas `getImageData`。宿主用 `https://app.local` 提供图片，
  正常情况同源可用；如果直接用浏览器打开 `index.html`，读不到 manifest，
  壁纸库会显示为空，背景回退到氛围光。
- 实例列表、下载数据目前是 `app.js` 里的静态数据，接宿主时替换成 IPC 拉取即可。
