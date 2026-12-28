# Transport 独立 Player 与 HTTPS 诊断

Windows x64 Mono，Unity 6000.3.13f1 或 6000.7.0f1。使用 Python 3.12、Node.js、已安装 Windows 构建模块的本机编辑器。curl 对照和超时反例还需支持 `proxy_used` 的系统 curl.exe。本目录在 UPM 导出范围之外。

## 在仓库根目录复验

以下示例用 PowerShell。将 `$archive` 指向待测 Transport 归档，确保编辑器位于版本名目录下的 Editor 子目录。输出路径必须全新。预览标签、旧包和演练包分开留证。

```powershell
$tools = 'Tests~/TransportAcceptance'
$editor = 'E:/UnityEditors/6000.7.0f1/Editor/Unity.exe'
$archive = 'D:/packages/com.gonglei.ggframework.ggnetwork.transport-1.0.0-pre.2.tgz'
$out = Join-Path $env:TEMP ('transport-' + [guid]::NewGuid().ToString('N'))
python -B -m unittest discover -s $tools -p 'test_*.py'
if ($LASTEXITCODE) { throw 'Gate tests failed' }
python "$tools/build.py" $editor "$out/build" $archive
if ($LASTEXITCODE) { throw 'Check editor.log' }
python "$tools/run.py" "$out/build/clean" "$out/regular" --host example.org --rounds 2
if ($LASTEXITCODE) { throw 'Keep all reports and diagnose the failed run' }
```

`build.py` 记录归档、锁与 DLL 的 SHA-256，导出可见成员并核对独立依赖。可加 `--previous 旧包路径`，在另一个新目录构建 baseline、upgrade、rollback 并对比场景、Prefab、数据及回退锁。逐个目录调用 `run.py` 验证对应 Player。

## 保留首败，分开判断

先用本机回环服务验证发送次数、快照、重定向、主动取消、下载互斥、文件保护、重试、析构和重建。`data/loopback.txt` 记录 29 项。然后只发一次 Transport 公网 GET，使用默认证书校验、12 秒请求超时和 15 秒观察上限。要求 200、Example Domain 正文、主线程完成、只释放一次且无遗留请求。每轮新建 Player 和回环服务。任何一轮失败，整条命令返回非零。

```powershell
python "$tools/run.py" "$out/build/clean" "$out/compare" --paired --host example.com --rounds 2
$comparisonExit = $LASTEXITCODE
python "$tools/stall.py" "$out/build/clean" "$out/negative"
if ($LASTEXITCODE -or $comparisonExit) { throw 'Inspect sample.json for each trial' }
```

- 默认保留既有代理变量，只对 localhost 和 127.0.0.1 补充回环例外。`--legacy-no-proxy` 仅复现旧脚本把目标加入 NO_PROXY 的行为。不同客户端对该变量的处理可能不同，不能凭它断言实际路由。
- `--curl` 只增加独立 curl 进程，避免同进程连接复用。`curlPhase` 记录 curl 最后完成的阶段，`proxy-or-tls` 表示已建立到代理的连接但未完成 HTTPS 握手。`unityCurlCodes` 包含整个 Player 内的错误码，回环超时与主动取消也会出现。
- `--paired` 同时启动原生 UnityWebRequest 和单独的 curl 进程。Unity 两条请求可能共用连接。curl 记录代理使用标志，以及自进程请求开始到解析、连接、TLS、首字节和结束的累计秒数。经代理时，连接耗时可能仅指连到代理。curl 结果不能代替 Player 的成功条件。
- `sample.json` 中 `timing` 按事件记录单调毫秒和 UTC 毫秒。`sent` 时刻是调用返回，`transport` 是首次观察完成，`end` 给出最大轮询间隔和在途数。`observer-deadline` 表示观察超期，和底层返回连接错误分开处理。`investigate-transport` 需要比对同轮 curl 和 player.log，单次分歧不足以证明封装缺陷。不要提交本机原始日志。
- `stall.py` 只监听 127.0.0.1 随机端口，接收连接后保持静默。先单独测 Transport，再并排测。只有在 29 项回环成功、外部步骤按期失败、请求已释放且没有误报成功时反例才通过。并排时核对两或三条实际连接，单独测时必须恰好一条。
- 公网不可达时保留失败，记录站点、时间、构件与网络环境。后续复验使用新目录。禁止借延长超时、忽略证书错误、自动换站或重试覆盖首败。

## 区分 15 秒观察超期

仅在 Windows Mono 测试 Player 中通过反射观察同一次发送的原生操作。诊断线程每 50 ms 采样主线程轮询时间，不调用 Unity API。用相同验收源码分别构建旧包和新包。在独立输出目录重复运行，每轮启动五个 Player。

```powershell
python "$tools/observe.py" "$out/old/clean" "$out/before" --before --rounds 2
if ($LASTEXITCODE) { throw 'Check baseline observations' }
python "$tools/observe.py" "$out/build/clean" "$out/after" --rounds 2
if ($LASTEXITCODE) { throw 'Inspect fixture samples' }
```

| 场景 | 必须看到的信号 |
| --- | --- |
| normal | 回环 200，单次释放。原生 isDone 允许比事件早一帧。 |
| missed | 只摘除 Transport 事件处理器，保留同一操作的独立事件记录。旧包到期仍挂起，新包通过主线程更新完成。 |
| cancel | 同样摘除处理器，在第一次观察到原生完成时取消，任务必须取消。 |
| pending | 仅此回环请求的原生上限设为 20 秒，服务器延迟 22 秒。15 秒时原生未完成，观察器取消并释放。 |
| freeze | 主线程暂停 15.5 秒，服务端在停顿期间写完响应，恢复后看到的 200 仍被拒绝。 |

`sample.json` 内 `timing.operation` 的 `doneMs` 是主线程首次看到 isDone 的时间，`eventMs` 是独立事件到达时间，均不能当作网络收包时刻。主线程轮询间隔与后台看到的轮询停顿均达 1 秒且后台采样间隔小于 500 ms 时，超期标为 `main-loop-gap`。若线程共同停顿、记录不全或仅见短暂时差，保留不确定性。`native-still-pending` 无法进一步断言具体网络阶段。`native-done-exchange-pending` 表示观察到原生完成而封装仍挂起。只有受控摘除事件的实验能直接说明该故障机制。

回环反例预期 Player 可能非零退出，由 observe.py 核对退出码、一次发送、服务端事件、任务终态和释放。所有回环场景的公网 pass 必须为 false。不要将这些场景混入公网通过率。生产代码不含反射、故障注入或后台采样线程。
