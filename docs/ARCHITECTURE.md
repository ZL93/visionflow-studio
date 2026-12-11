# Halcon Vision Studio 项目架构分析

> 本文档基于对当前仓库源码的实际走查生成，覆盖解决方案结构、模块依赖、核心运行时、AI 子系统与通讯体系，并给出架构评估与扩展指引。
> 适用读者：需要快速理解代码组织、定位修改点或编写自定义算子的开发者。

---

## 1. 项目定位与技术栈

Halcon Vision Studio 是一个面向工业现场的**机器视觉低代码平台**，核心能力是把「视觉方案搭建、参数调优、设备对接」三件事分别交给可视化流程编辑器、闭环调参工具和统一通讯驱动中心，并内置一个能**直接操作软件**的 AI 视觉工程师助手（Copilot + MCP Server）。

| 维度 | 选型 |
|---|---|
| 运行时 | .NET 10（`net10.0` / `net10.0-windows`） |
| 语言 | C# 13（使用 `field` 关键字等预览语法） |
| UI 框架 | WPF + MahApps.Metro（`AAAandSphinx.MahApps.Metro` 3.0.0.2） |
| 架构框架 | Prism 9（MVVM + 模块化 + Unity DI） |
| 视觉算法 | Halcon（`halcondotnet`，本地 DLL 引用） |
| 通讯 | MQTTnet 4.x、S7netplus 0.20、System.IO.Ports 10.x；MC/FINS 自实现 |
| 相机 | 海康 `MvCameraControl.Net`、Halcon 通用采集 |
| 密钥保护 | DPAPI（本地加密） |
| 序列化 | System.Text.Json |

---

## 2. 解决方案结构

解决方案 `HalconVS.slnx` 按职责划分为四个逻辑文件夹：

```
HalconVS.slnx
├── CameraSdk/        相机 SDK 抽象与品牌实现
│   ├── AAAandSphinx.Vision.SDK          (ICamera 统一接口 + 枚举/配置)
│   ├── AAAandSphinx.Vision.SDK.HK       (海康实现，引用 MvCameraControl.Net)
│   └── AAAandSphinx.Vision.SDK.Halcon   (Halcon 通用采集实现)
│
├── VisionStudio/     主平台分层
│   ├── HalconVisionStudio.Shared        (共享库：抽象/运行时/通讯/诊断/参数/主题)
│   ├── HalconVisionStudio.Core          (算子注册中心 + 运行模型)
│   ├── HalconVisionStudio.UI            (工作流编辑器/对话框/工具箱/主题令牌)
│   ├── HalconVisionStudio.AI            (Copilot 引擎/MCP Server/工具目录/配置)
│   └── HalconVisionStudio               (主程序：入口/主界面/服务/ViewModel)
│
├── Demo/             相机 SDK 独立演示
│   ├── Demo.SDK.Halcon
│   └── Demo.SDK.HIK
│
└── Plugins/          13 个算子插件程序集（Plugin.Handle.*）
```

### 2.1 项目依赖关系

依赖方向严格自上而下，**Shared 是最底层公共契约**，Core 与 AI 依赖 Shared，UI 依赖 Shared，主程序聚合全部：

```
                    ┌─────────────────────────┐
                    │   HalconVisionStudio    │  主程序 (net10.0-windows)
                    │   App / MainWindow      │
                    └───────────┬─────────────┘
        ┌───────────┬───────────┼───────────┬──────────────┐
        ▼           ▼           ▼           ▼              ▼
   ┌────────┐  ┌────────┐  ┌────────┐  ┌────────┐   ┌──────────────┐
   │  .AI   │  │ .Core  │  │  .UI   │  │.Shared │   │ Plugins/*    │
   └───┬────┘  └───┬────┘  └───┬────┘  └────────┘   └──────┬───────┘
       │           │           │            ▲              │
       │           │           └────────────┤              │
       └───────────┴────────────────────────┴──────────────┘
                         全部依赖 Shared / Core
   Plugins/* ──► Core + Shared （部分引用相机 SDK）
   SDK.HK / SDK.Halcon ──► SDK
```

关键依赖事实（来自 `.csproj` 走查）：

- **Shared** 不依赖任何上层项目，仅引用 Prism.Core、MahApps、通讯库与 halcondotnet——它是契约与基础设施层。
- **Core** 依赖 Shared，提供 `ControlCenter`（注册中心）与 `HandleRunModel`（节点运行模型）。
- **AI** 依赖 Shared + Core，**不依赖 UI**——AI 通过接口 `IVisionStudioContext` / `IVisionStudioAutomationService` 与主程序解耦，具体桥接由主程序的 `VisionStudioContextAdapter` 实现。
- **UI** 依赖 Shared（含 Prism.Wpf），提供编辑器控件与对话框视图。
- **主程序** 直接 `ProjectReference` 全部 13 个插件项目，确保插件 DLL 被复制到输出目录供运行时扫描。
- **插件** 统一依赖 Core + Shared；`ImageInput` 额外引用海康 SDK，`DeviceCommunication`/`Logic` 等引用 Prism.Wpf。

> 设计意图：AI 与 UI 之间没有编译期耦合，二者都面向 Shared 中的抽象编程，由主程序在启动时装配。这是「AI 与软件同源」可维护性的结构基础。

---

## 3. 分层架构与职责

### 3.1 Shared —— 契约与基础设施层

| 子目录 | 职责 | 关键类型 |
|---|---|---|
| `Abstractions/` | 算子与运行时的核心接口 | `IHandle`、`IHandleControl`、`IHandleParameter`、`IHandleRunModel`、`IHandleDataSlots`、`IHandleRegisterModel`、`IWorkflowNodePosition` |
| `Handles/` | 算子基类体系 | `HandleBase`、`ParameterHandleBase<T>`、`HandleDialogBase`、`HandleAttribute`、`HandleException`、`HandleStatus`、`HandleInputGuard` |
| `Runtime/` | 节点间数据载体与运行时工具 | `RunParameter`、`RunSlot`、`RunOutputKeys`、`WorkflowVariableStore`、`ExecutionTimeFormatter`、`IHandleRuntimeResourceOwner`、`ReferenceEqualityComparer` |
| `Workflow/` | 输入绑定模型 | `WorkflowInputBinding` |
| `Communication/` | 通讯驱动中心与协议实现 | `CommunicationCenter`、`CommunicationDrivers.*`、`PlcDrivers`、`FrameExtractor` |
| `Diagnostics/` | 统一执行日志 | `ExecutionLogService`、`ExceptionFormatter` |
| `Data/` | 方案持久化 | `SchemeData`、`SchemePersistenceService`、`WorkflowPresetBuilder` |
| `Parameters/` | 参数编辑器特性 | `BaseMeasureParameter`、`DriverOptionsAttribute`、`FeatureMeasureParameter` 等 |
| `Dialogs/` | 对话框 ViewModel 基类 | `ParameterDialogViewModel`、`ShapeDrawDialogViewModel`、`MeasureDialogViewModelBase`、`ParameterBindingSupport` |
| `Halcon/` | Halcon 辅助 | `HalconDisplayHelper`、`HalconTupleHelper`、`HalconValueConverter`、`HalconShapeModelResource` |
| `Themes/` | 主题管理 | `AppThemeManager` 等 |

### 3.2 Core —— 注册与运行模型层

- **`ControlCenter : IHandleControl`**：算子注册中心。内部维护 `Dictionary<string, IHandleRegisterModel>`，并暴露 `ICollectionView HandleView` 供工具箱 UI 分组绑定。重复注册抛 `HandleException(E_HANDLE_ALREADY_REGISTERED)`。
- **`HandleRegisterModel`**：从算子类型反射读取 `[Handle]` 特性，生成键名、显示名、分类、图标等元数据。
- **`HandleRunModel : BindableBase, IHandleRunModel, IWorkflowNodePosition`**：画布上一个节点的完整运行时视图对象。
  - 通过 `ContainerLocator.Container.Resolve(registerModel.Handle)` 从 DI 解析算子实例；
  - 维护 `Status` / `StatusMessage` / `LastElapsed` / `IsSelected` / `X` / `Y`；
  - 管理 `InputBindings`（数据槽绑定 + 参数属性绑定两种模式）；
  - `ExecutionCondition` 支持节点级 `$Key$` 插值条件跳过。

### 3.3 UI —— 视图与编辑控件层

- `Workflow/WorkflowEditor.xaml(.cs)`：流程画布（点阵背景、贝塞尔流线、框选/缩放/平移、自动布局）。
- `Toolbox/ToolboxPanel.xaml(.cs)`：算子工具箱，绑定 `ControlCenter.HandleView` 按分类分组。
- `Dialogs/`：`ParameterDialogView`、`ShapeDrawDialogView`、`NoParameterPreviewDialogView`、`MetroDialogWindow`（Prism 对话框宿主）。
- `Themes/`、`Converters/`、`Controls/`：设计令牌主题、值转换器、自定义控件。

### 3.4 AI —— 智能体子系统

| 子目录 | 职责 |
|---|---|
| `Tools/` | `VisionToolCatalog`（统一工具目录 + 分发器）、`VisionStudioAutomationService`（工具实现）、`IVisionStudioContext`（UI 能力抽象） |
| `Copilot/` | `VisionCopilotEngine`（多轮对话/工具循环/上下文裁剪）、`OpenAiCompatibleClient`（HTTP 流式客户端）、`CopilotModels` |
| `Mcp/` | `McpServer`（HTTP + SSE，JSON-RPC 2.0，回环监听 + Token 鉴权 + 限流） |
| `Config/` | `AiSettings`（服务商预设/密钥）、`LlmProviderCatalog`、`VisionModelDetector` |

### 3.5 主程序 —— 装配与宿主层

- `App.xaml.cs`：Prism 入口，负责启动屏、模块目录配置、DI 注册、全局异常兜底、退出清理。
- `Bootstrap/PluginModuleRegistry.cs`：扫描 `Plugin.Handle.*.dll` 自动注册 Prism 模块。
- `Services/`：`WorkflowExecutionEngine`（执行核心）、`VisionStudioContextAdapter`（AI↔UI 桥接）、`SchemeFileService`、`RecentSchemeService`、`DemoSchemeService`、`SchemeLoadingWindowHost`。
- `ViewModels/`：`MainViewModel`（主状态，约 154KB）、`WorkflowViewModel`、`VisionCopilotViewModel`、`WorkflowExecutionRecord`、`DisplayOutputItem`/`DisplaySourceItem`。
- `Views/`：主窗口、通讯管理页、变量管理页、AI 面板、日志查看器、启动屏、系统设置。

---

## 4. 核心运行时：算子插件体系

### 4.1 算子契约

每个视觉算子实现 `IHandle`：

```csharp
public interface IHandle : IDisposable
{
    RunParameter RunParameter { get; }          // 节点间数据载体
    IHandleParameter HandleParameter { get; }   // 用户可编辑参数
    IHandleRunModel ContextRunModel { get; set; }
    IReadOnlyList<object> ContextInputBindings { get; set; }
    Geometry IconGeometry { get; }
    void SetRunParameter(RunParameter parameter);
    void Handle();                              // 执行入口
    void EditParameters();                      // 弹出参数对话框
    void ReleaseResources();
    event EventHandler<ImageDisplayEventArgs> OnImageDisplay;
}
```

基类 `HandleBase` 提供对话框调度、`RunParameter` 生命周期管理与 `Dispose` 模式；`ParameterHandleBase<TParameter>` 进一步自动创建强类型参数实例，子类只需实现 `Handle()`。

### 4.2 零侵入注册流程

```
启动 → App.ConfigureModuleCatalog
     → PluginModuleRegistry.RegisterModules
        扫描 Plugin.Handle.*.dll → 加载 IModule 实现 → AddModule
     → Prism 初始化各模块 OnInitialized
        反射扫描本程序集所有 IHandle 具体类
        → new HandleRegisterModel(type) 读取 [Handle] 特性
        → ControlCenter.Register(key, model)
     → HandleView.Refresh() → 工具箱 UI 分组展示
```

- 插件程序集命名约定：`Plugin.Handle.*.dll`，且至少含一个具体 `IModule` 实现。
- 扫描顺序按「程序集名 → 类型全名」排序，保证注册稳定性。
- 单个程序集加载失败被静默跳过，不阻断其他模块。
- 每个插件模块（如 `PreprocessingModule`）在 `OnInitialized` 中自扫描注册算子，并在 `RegisterTypes` 中注册自定义对话框。

> 扩展只需：实现 `IHandle` + 参数类 + `[Handle]` 特性，编译为 `Plugin.Handle.*.dll` 丢入输出目录即完成注册，无需修改主程序。

### 4.3 节点间数据流：RunParameter

`RunParameter` 是节点间传递的核心载体：

- `HOutput`：主输出 HObject（图像/区域/XLD），串联默认传递；
- `RawImage` / `GrayImage`：原始彩色 / 灰度图；
- `Outputs` / `Inputs`：命名输出/输入字典，新算子用键值对扩展，无需改类；
- `Success`（`bool?`）：**软失败标记**——算子正常返回但业务失败（如通讯超时），不中断流程，下游可按输出键分支；
- `sharedResources`：**零拷贝共享语义**——上游共享的 HObject/HTuple 由上游管理生命周期，本实例 Reset 时不释放共享资源，仅释放自己新生成的输出，避免长流程重复图像拷贝与内存泄漏。

### 4.4 输入绑定

`HandleRunModel.RefreshInputBindings()` 构建两类绑定：

1. **数据槽绑定**：算子实现 `IHandleDataSlots` 时按声明的 `InputSlots` 生成；否则回退默认「输入图像/区域」槽（图像输入类算子除外）。
2. **参数属性绑定**：反射扫描参数对象的可读写简单类型属性（枚举/string/bool/数值/HTuple），生成 `parameter:属性名` 绑定项，使上游测量值可直接驱动下游算子参数。

刷新时按 `TargetInputKey` 保留用户已配置的来源，避免重配。

---

## 5. 工作流执行引擎

`WorkflowExecutionEngine`（主程序 `Services/`，约 1025 行）是从 `MainViewModel` 拆出的执行核心，通过 `IExecutionEngineHost` 接口与宿主回调解耦——引擎不持有 UI 状态属性，所有状态写回宿主。

执行管线：

```
ExecuteWorkflowCoreAsync
  ├─ 重入守卫（IsExecuting，连续运行循环可绕过）
  ├─ 重置所有节点 RunParameter 与状态
  ├─ GetExecutionOrder：拓扑排序
  ├─ 并行模式：ScanParallelHazards 风险扫描 + 告警
  ├─ 逐节点：
  │    ├─ 条件求值（ExecutionCondition，$Key$ 插值）→ 跳过
  │    ├─ 输入装配（连线传播 + 显式绑定 + 变量源注入）
  │    ├─ 节点执行（后台线程 + 超时看门狗 CancellationToken）
  │    ├─ 软失败传播（上游失败 → 下游数据消费者自动跳过）
  │    └─ 写执行记录 + 日志 + 耗时
  └─ 结果汇总 + 视口切到末个有输出节点
```

特性：单步 / 全流程 / 连续运行、节点级超时看门狗、撤销重做、执行历史与耗时分析、并行分支并发（默认串行向后兼容）。

---

## 6. AI 子系统：同源工具架构

### 6.1 统一工具目录

`VisionToolCatalog` 是**单一事实来源**：内置 Copilot（OpenAI Function Calling）与 MCP Server（`tools/call`）共用同一份 `VisionToolDefinition`（名称 + 描述 + JSON Schema + 执行器）与同一个 `ExecuteAsync` 入口。

- 当前代码定义 **56 个工具**（`new VisionToolDefinition` 计数；README 标称 44，以源码为准）。
- 每次调用统一经 `ExecutionLogService.AiTool` 记录耗时、成败、结果摘要与异常堆栈——一条埋点全覆盖审计。
- 工具实现集中在 `VisionStudioAutomationService`（约 67KB），通过 `IVisionStudioContext` 访问 UI 能力。

### 6.2 UI 桥接

`VisionStudioContextAdapter : IVisionStudioContext` 把 `MainViewModel` 能力桥接给 AI，所有 UI 读写经 `RunOnUiAsync` 调度到 UI 线程。AI 项目本身不引用 UI/主程序，实现编译期解耦。

### 6.3 Copilot 引擎

`VisionCopilotEngine` 管理多轮对话与工具循环：

- 系统提示词内置「视觉专家工程师」角色与工具使用规范；
- 上下文 token 预算（`MaxContextTokens = 24000`）超出裁剪最早历史；
- 单条工具结果回填上限（`MaxToolResultChars = 6000`）超长截断；
- `capture_viewport_image` 收集的图片附加到下一轮用户消息，实现「AI 看图调参」；
- 支持推理模型 `reasoning_content` 可视化、纯文本模型自动降级。

### 6.4 MCP Server

`McpServer`（HTTP + SSE，JSON-RPC 2.0）安全模型：

- 仅监听 `127.0.0.1`/`localhost` 回环；
- 默认强制 Token 鉴权（Bearer / `?token=` / `X-MCP-Token`），令牌 DPAPI 保护；
- 不返回 `Access-Control-Allow-Origin`，阻断浏览器跨域读取；
- 并发上限 8（`SemaphoreSlim`），超限返回 429。

外部 AI 客户端（Cursor/Claude/ZCode）可挂载本软件，`halcon-mcp-bridge.py` 提供 stdio 桥接。

---

## 7. 通讯驱动中心

`CommunicationCenter`（静态类）集中管理全部驱动配置与运行实例：

- 配置持久化到 `%APPDATA%\HalconVisionStudio\communication_drivers.json`，改动即保存；
- 驱动实例按配置名缓存（长连接复用），`Revision` 变化时自动重建；
- 通讯算子通过 `GetDriver(name)` 按名引用，与协议解耦——换 TCP 为串口只改驱动配置，不改流程；
- `TrafficReported` 事件供报文监视器与「接收触发流程」订阅（驱动后台线程触发，消费方自行调度线程）。

协议覆盖（`CommunicationDrivers.*` / `PlcDrivers`）：

| 类别 | 协议 |
|---|---|
| 网络 | TCP 客户端/服务端、UDP、WebSocket |
| 串口 | RS232/485 |
| 工业总线 | Modbus TCP / Modbus RTU（CRC16） |
| 消息 | MQTT（发布/订阅，主题通配） |
| PLC 品牌 | 西门子 S7（S7netplus）、三菱 MELSEC MC（4E 二进制帧，自实现）、欧姆龙 FINS/TCP（自实现） |
| 调试 | 虚拟回环驱动 |

`FrameExtractor` 提供定长 / 结束符 / 帧头帧尾 / 长度字段四种组帧模式，残帧自动留存。

---

## 8. 相机 SDK 抽象

`ICamera : IDisposable` 统一封装不同品牌相机的通用操作：设备枚举、软/硬触发采集、曝光/增益/触发延迟/IO 配置。

- `AAAandSphinx.Vision.SDK`：接口 + 枚举（`ETriggerMode`/`ETriggerSource`/`ETriggerPolarity`/`EIOLines`/`ELineMode`/`ELineStatus`/`ECameraBrand`）+ `CameraConfig` + `BaseCamera`。
- `SDK.HK`：`CameraHik`，海康 `MvCameraControl.Net` 实现。
- `SDK.Halcon`：`CameraHalcon`，Halcon 通用采集实现。
- 图像回调以 `System.Drawing.Bitmap` 传递（`ImageCallbackEvent`），与 Halcon 的 HObject 在算子层转换。

`Demo.SDK.*` 为独立 WinForms 演示，验证 SDK 可用性。

---

## 9. 持久化与诊断

### 9.1 方案持久化

`SchemeData`（当前 `Version = 2`，缺字段视为旧版 v1）：一个方案含多个 `WorkflowData`，每个流程含 `Nodes` / `Connections` / `DisplaySources`，节点通过 `RegisterKey` 在 `ControlCenter` 找回算子类型恢复参数与坐标。`SchemePersistenceService` 负责序列化，`WorkflowPresetBuilder` 提供标准方案模板。

### 9.2 统一执行日志

`ExecutionLogService` 记录四类事件：流程运行 / 算子执行（含耗时与输出摘要）/ AI 工具调用 / 大模型请求，失败带完整异常堆栈。落盘到应用根目录 `logs\`，按天分文件、10MB 轮转、保留 14 天；AI 失败请求完整报文单独落盘。`App` 全局异常兜底先写日志再提示（同类异常 10 秒限流防弹框洪水）。

---

## 10. 架构评估

### 10.1 优势

1. **清晰的分层与依赖倒置**：Shared 契约层稳定，AI/UI 互不引用，由主程序装配，可维护性与可测试性好。
2. **零侵入插件体系**：约定命名 + 反射注册 + DI 解析，新增算子无需触碰主程序，热插拔分类展示。
3. **零拷贝执行语义**：`RunParameter.sharedResources` 明确共享资源生命周期归属，长流程无重复图像拷贝。
4. **AI 与软件同源**：Copilot 与 MCP 共用工具目录与执行入口，单一埋点全审计，避免两套分发器漂移。
5. **协议解耦的通讯中心**：算子按名引用驱动，换协议零流程改动，长连接复用 + 配置修订自动重建。
6. **全链路可观测**：执行/工具/请求四类日志 + 耗时 + 堆栈 + 报文落盘。

### 10.2 需关注的点

| 项 | 现状 | 建议 |
|---|---|---|
| `MainViewModel` 体量 | 约 154KB，承载大量主状态与命令 | 执行核心已拆出 `WorkflowExecutionEngine`，可继续按职责拆分（方案管理/显示输出/通讯触发等） |
| 工具数量口径 | README 标称 44，源码实际 56 个定义 | 统一文档与代码口径，避免对外宣传偏差 |
| 静态全局状态 | `CommunicationCenter`、`WorkflowVariableStore.CurrentWorkflowName` 等静态成员 | 单元测试与多实例场景需注意隔离；当前单进程桌面模型下可接受 |
| 插件加载失败静默跳过 | `PluginModuleRegistry` catch 后 `yield break` | 现场排障时建议补充失败程序集的日志记录，便于定位缺依赖 |
| 自实现 PLC 协议 | MC/FINS 帧结构经多源核对 | 首用建议现场联机验证（README 已提示） |

---

## 11. 扩展指引：编写自定义算子

```csharp
// 1. 参数类：实现 IHandleParameter
public class MyParameter : IHandleParameter
{
    [DisplayName("半径")]
    public double Radius { get; set; } = 10;
    public IHandleParameter Clone() => (MyParameter)MemberwiseClone();
    public void Reset() => Radius = 10;
}

// 2. 算子类：[Handle] 特性 + 继承 ParameterHandleBase<T>
[Handle("我的算子", "MyOperator", "说明：做什么用", "自定义分类")]
public class MyHandle : ParameterHandleBase<MyParameter>, IHandleDataSlots
{
    public MyHandle(IDialogService dialogService) : base(dialogService) { }

    public override void Handle()
    {
        // 从 RunParameter 取上游图像/区域，SetOutput 输出结果
    }
}

// 3. 模块类：实现 IModule，OnInitialized 中自扫描注册（参考 PreprocessingModule）
```

参数属性支持 `[Range]`（滑条 + 越界校验）、`[FileDialog]`（文件选择）、`[DriverOptions(...)]`（通讯驱动下拉，自动过滤类型）等编辑器特性。编译为 `Plugin.Handle.*.dll` 放入输出目录即完成注册。

---

## 12. 关键文件索引

| 关注点 | 文件 |
|---|---|
| 应用入口 / DI / 异常兜底 | `HalconVisionStudio/App.xaml.cs` |
| 插件模块扫描 | `HalconVisionStudio/Bootstrap/PluginModuleRegistry.cs` |
| 算子注册中心 | `HalconVisionStudio.Core/Registration/ControlCenter.cs` |
| 节点运行模型 | `HalconVisionStudio.Core/Runtime/HandleRunModel.cs` |
| 算子契约 / 基类 | `HalconVisionStudio.Shared/Abstractions/IHandle.cs`、`Handles/HandleBase.cs`、`Handles/ParameterHandleBase.cs` |
| 节点数据载体 | `HalconVisionStudio.Shared/Runtime/RunParameter.cs` |
| 执行引擎 | `HalconVisionStudio/Services/WorkflowExecutionEngine.cs` |
| AI 工具目录 | `HalconVisionStudio.AI/Tools/VisionToolCatalog.cs` |
| AI↔UI 桥接 | `HalconVisionStudio/Services/VisionStudioContextAdapter.cs` |
| Copilot 引擎 | `HalconVisionStudio.AI/Copilot/VisionCopilotEngine.cs` |
| MCP Server | `HalconVisionStudio.AI/Mcp/McpServer.cs` |
| 通讯驱动中心 | `HalconVisionStudio.Shared/Communication/CommunicationCenter.cs` |
| 方案持久化 | `HalconVisionStudio.Shared/Data/SchemeData.cs` |
| 相机接口 | `AAAandSphinx.Vision.SDK/SDK/ICamera.cs` |
| 插件模块示例 | `Plugins/Preprocessing/PreprocessingModule.cs` |

---

*本文档由源码走查生成，反映生成时的代码状态；后续重构请同步更新。*