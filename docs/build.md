# 从源码构建 Windows 版

日常使用请下载 [Releases](https://github.com/arcer0/hfut-ai4s-relay/releases/latest) 里的 Windows 压缩包。以下步骤供维护者复现构建。

## 环境

- Windows x64，PowerShell 7，系统自带的 .NET Framework 4.x 编译器。
- Node.js 24.19.0 x64 和 npm。此版本与发行包中的 Node.js 许可文件对应。
- 在仓库根目录打开 PowerShell。测试会临时使用本机端口 `18792`，不需要登录学校账号。

```powershell
npm ci --ignore-scripts --prefix runtime
.\build.ps1
```

脚本将可执行文件、运行环境和扩展复制到独立的构建目录。测试只使用模拟响应，并在临时目录生成配对文件。构建成功后，`dist` 里会出现 ZIP 和对应的 `SHA256SUMS`。每次构建都应重新计算校验值。

## 验证范围

自动测试覆盖托盘状态判定、扩展配对、目录和对话请求、密钥转发、异常断流、结束原因和工具调用字段。测试不会把对话发到学校。发布前还应在允许的网络环境中，核对 Edge 扩展加载、本人认证和实际客户端调用。

## 依赖与发布

- [Node.js](https://github.com/nodejs/node/tree/v24.19.0) 的许可文件位于 `runtime/LICENSE-node`。
- [ws](https://github.com/websockets/ws) 使用 MIT 许可，随包附带 `runtime/node_modules/ws/LICENSE`。
- 发布时只上传构建输出和校验文件。不要把已运行的目录重新打包，尤其不要提交 `edge/pair.js`、客户端配置或身份认证资料。
