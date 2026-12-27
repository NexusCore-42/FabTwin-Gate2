# Gate 4B 配方实验室与验收

候选待独立复审。使用当前工作树，单独检出 HEAD 会缺少未提交成果。见 [候选与验收数据](acceptance.json)。

## 在 Studio 验证

1. 在仓库根目录运行下列命令。若本机 [Live Studio](http://127.0.0.1:17684/live) 已运行，可直接打开。
   
```powershell
npm.cmd --prefix frontend run build
dotnet run -c Release --project src/FabTwin.Server -- --port 17684 --root D:/code/fab
```

2. 选择「配方实验室」和 v2，创建会话，点击顶部「配方」。在控制面板运行至 50 µs。作业在 32 µs 绑定，首片从 36 µs 开始加工。输入操作员、原因并勾选确认，停用版本后继续运行。已启动的整个 CJ 保持原快照，两片各加工 35 µs。历史检查只读，可核对绑定与停用的先后。
3. 新建 v3 会话并运行。预期显示 RMS_NOT_APPROVED，设备没有加工记录，MES Lot 和 Visit 挂起。v1 为正常对照，每片 10 µs。每次创建会话从独立的初始目录开始，停用只影响当前会话。
4. 自动浏览器复验可用 `node frontend/scripts/recipes.mjs 17684 artifacts/gate4b/browser-review`。请使用新的输出目录。

## 范围与证据

- 场景 `scenarios/acceptance/gate4b_recipe.yaml` 的 recipes.releases 提供经配置批准的版本，production.revision 选择一个场景级版本号。Body 按 CanonicalJson 规范化后计算 SHA-256。摘要保护内容一致性，不能证明签发人身份。重复键或错误摘要在导入时阻断。
- ProcessControl 以 RecipeCatalogPublished、RecipeWithdrawn、RecipeDenied 维护目录与停用记录。CLI RecipeGateway 通过真实 MES Visit 校验产品、工序、载具和晶圆范围。设备在 PJ 创建时取得摘要，在 CJ 启动时再次校验并冻结版本、摘要、工艺参数、Visit、PJ、CJ 与绑定时点。未批准、缺版、已停用、设备或腔室不匹配、参数越界均阻断加工。设备按快照调度，审计核验加工起点与到期时间。
- 沿用原有设备作业事实、JSONL、检查点和历史读取。设备 reducer 核查绑定不可改变。原有无版本场景保留既有行为。仅支持单阶段时长窗口、本地仿真取方和人工停用，未实现在线编辑或签批、跨设备版本分发、自动改派、真实 SEMI 协议。三版本验证针对同一单批两片场景，不外推到任意多工艺组合。
- Release 构建 0 错误 0 警告。后端 471 通过，含 12 项配方测试和原六批生产测试。前端 30 通过。两者均 0 失败 0 跳过。前端构建有 Three.js 分块大小提示。首轮专项有 9 项因测试在会话关闭前读取独占日志而失败，调整读取时机后 12 项全部通过。两版开工后停用的断点恢复日志与连续运行完全相同。未单独重跑旧六批 CLI 长回放。
- 三个版本的重复执行日志逐字节一致。各自回放的状态、检查点、日志哈希以及 recipe-evidence.json 与在线一致。v3 运行及回放均预期退出码 4，人工处置有明确原因。浏览器另测 v2 运行中停用和 v3 拒绝，并比较各自终点的历史及在线 RMS、作业数据。
- 原始材料在 `artifacts/gate4b/`。查看 build-release.log、gate4b.trx、test.log、node.log、frontend.log、rms-tests.log、rms-second.log、browser.log、browser/、verification.json。v1 至 v3.yaml 是三份输入，final1 至 final3 对应在线目录与同名 .jsonl，后缀 -r 为回放。使用新的输出路径复跑。

```powershell
dotnet test FabTwin.sln -c Release -m:1
npm.cmd --prefix frontend test
dotnet run -c Release --project src/FabTwin.Cli -- gate3b-run scenarios/acceptance/gate4b_recipe.yaml artifacts/gate4b/review.jsonl --report-dir artifacts/gate4b/review
dotnet run -c Release --project src/FabTwin.Cli -- gate3b-replay artifacts/gate4b/review.jsonl --report-dir artifacts/gate4b/review-r
```

## 身份复验

在根目录用 Node 执行下列只读检查。清单包含已跟踪和未跟踪的源码、项目、场景与脚本，沿用 Gate 4A 范围。文档及本轮生成日志不参与源码摘要。

```js
import fs from 'node:fs'
import {execFileSync} from 'node:child_process'
import {createHash} from 'node:crypto'
import assert from 'node:assert/strict'
const git=(...args)=>execFileSync('git',args,{encoding:'utf8'})
const dir='artifacts/gate4b/',read=p=>fs.readFileSync(dir+p,'utf8').replace(/^\uFEFF/,''),json=p=>JSON.parse(read(p+'.json'))
const write=(p,v)=>fs.writeFileSync(p,JSON.stringify(v,null,2)+'\n')
const sha=b=>createHash('sha256').update(b).digest('hex')
const files=git('ls-files','--cached','--others','--exclude-standard','-z').split('\0').filter(p=>p&&fs.existsSync(p)&&(/^(src|tests|frontend|scenarios|scripts|configs)\//.test(p)||!p.includes('/')||p==='artifacts/gate3b/scenario-verification.json')).sort()
const entries=Object.fromEntries(files.map(p=>[p,sha(fs.readFileSync(p))]))
const candidate={head:git('rev-parse','HEAD').trim(),branch:git('branch','--show-current').trim(),changes:git('status','--short','-uall').trimEnd().split('\n'),fileCount:files.length,sourceHash:sha(JSON.stringify(entries)),files:entries}

const accepted=json('candidate-manifest')
assert.equal(candidate.head,accepted.head)
assert.deepEqual(candidate.files,accepted.files)
assert.equal(candidate.sourceHash,accepted.sourceHash)
console.log(candidate.fileCount,candidate.sourceHash)
```
