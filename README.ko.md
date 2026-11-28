# Yogabase

한국어 | [English](README.md)

> **2026-10-27:** 영문 README가 Yogabase 제품 전체를 설명하는 문서로 다시 쓰였습니다(제품 개요, 기능, 콘솔, 설치, 이번 릴리스에 포함되지 않는 것, 그리고 SDK). 이 한국어 문서는 그 이전 판을 따르며, 제품 설명은 [영문 README](README.md)를 기준으로 합니다.

**Yogabase** 기반 애플리케이션을 위한 클라이언트 SDK 프리뷰입니다.

Yogabase는 표준을 준수하는 모든 Kubernetes 클러스터에 설치되어, 애플리케이션 개발자에게 관리형 데이터베이스와 함께 로그인, Lambda, 스토리지, realtime, 호스팅 게임 서버를 제공하는 .NET 10 Control Plane입니다. 이 저장소는 Yogabase 제품 자체, 즉 Helm 차트, 이미지, Control Plane 및 릴리스 그래프와 분리되어 있으며, 제품에서 가져오는 것은 제품이 게시한 OpenAPI 계약의 바이트 단위로 동일한 사본뿐입니다. 이곳에는 애플리케이션용, 워크로드 전달용, runtime-host용, Lambda 컨텍스트용 클라이언트 라이브러리와 Editor 게시 도구를 갖춘 Unity 패키지, 진단용 샘플, 그리고 이들의 계약 픽스처가 있습니다. Kubernetes 오퍼레이터, 클라우드 프로비저닝 도구 또는 범용 관리 SDK가 아닙니다.

> **상태:** 이 저장소의 소스는 GitHub(https://github.com/DrGyugyu/Yogabase.SDKs)에서 Apache-2.0으로 공개되어 있습니다. 패키지는 이 소스에서 빌드하는 프리뷰이며, 아직 어떤 레지스트리(NuGet, npm, PyPI, Maven Central, pub.dev, UPM 레지스트리)에도 올라가 있지 않으므로 각 패키지는 체크아웃에서 가져다 씁니다.

> **상태, 2026-10-21:** 사용자가 세 번째 언어를 요청하기 전까지 SDK 언어는 두 가지입니다. 지원되는 클라이언트는 .NET(Unity 빌드 포함)과 TypeScript이며, 둘 다 여전히 프리뷰입니다. Java, Python, Dart 패키지는 동결되었습니다(소유자 결정, 2026-10-21). 이 패키지들의 코드는 지금 그대로 저장소에 남고 아무것도 삭제되지 않지만, 사용자가 요청하기 전까지는 유지 관리, 재생성, 테스트를 하지 않으며 제품의 계약 변경에도 맞추지 않습니다. 이 세 언어에 대한 동등성(parity) 기록(`docs/PARITY_*.md`)과 `docs/REGENERATION.md` 실행도 중단됩니다. 아래 패키지 표의 해당 행은 마지막으로 기록된 사실을 그대로 유지합니다. 예외가 하나 있습니다(2026-11-25와 2026-11-26). refresh가 거절된 세션을 끝내는 수정과, 이어서 로그인한 사용자의 id, 게이트웨이에서의 로그아웃, 복구 코드 로그인을 이 세 패키지의 작성된 로그인 코드에도 적용했고, 그 날들에 각 패키지의 테스트를 실행했습니다(패키지 표 참고).

## Yogabase가 하는 일

Yogabase는 팀이 Kubernetes에서 데이터베이스와 애플리케이션 백엔드를 생성, 배포, 관찰 및 운영할 수 있는 하나의 권위 있는 위치를 제공합니다. 첫 범위는 **Yogabase Core**입니다. 여기에는 관리형 YugabyteDB 수명 주기, 지원되는 데이터베이스 API인 **YSQL**, Blazor Console, 중앙 Control Plane이 포함되며, 그 주변의 애플리케이션 플랫폼이 로그인, Lambda, 스토리지, realtime, 호스팅 게임 서버를 더합니다. 클러스터 프로비저닝은 AWS, Azure, Google Cloud, Oracle Cloud 프로필을 갖춘 선택적 바인딩이며, 아직 적격성 검증을 통과한 프로필은 없습니다.

Yogabase는 하나의 Helm 차트와 하나의 조정된 이미지 제품군으로 이루어진 단일 Kubernetes 제품이며, 로컬 k3d 클러스터부터 Amazon EKS까지 표준을 준수하는 모든 Kubernetes 클러스터에 설치됩니다. AWS Marketplace 등록 상품은 이 제품의 선택적 배포 경로 중 하나일 뿐 제품의 정체성이 아닙니다. 차트에는 두 가지 설치 모드가 있습니다.

| 모드 | 역할 |
|---|---|
| `control-plane` | 권위 있는 Control Plane, Console, REST API, fleet gateway, 청구, 로컬 actuator/agent 및 전용 YSQL 카탈로그(기본값 RF1)를 실행합니다. Pulumi 프로비저닝 워커는 프로비저닝이 활성화된 경우에만 렌더링되고, Marketplace entitlement와 계량은 AWS Marketplace 바인딩이 구성되지 않는 한 휴면 상태로 남으며, Yogabase 소유 오브젝트 스토어는 선택 사항입니다. |
| `member` | 각 관리 클러스터에 설치되는 경량 서비스를 실행합니다. 즉, 아웃바운드 fleet agent와 결정론적 로컬 actuator이며, 선택적으로 Yogabase 소유 오브젝트 스토어도 실행합니다. |

Control Plane은 Yogabase에서 허용된 관리 의도의 유일한 출처입니다. member는 인바운드 관리 API를 노출하지 않고, 제품 정책을 결정하지 않으며, 동등한 Control Plane이 되지 않습니다. member는 상호 TLS 인증을 사용하는 gRPC로 Control Plane에 **아웃바운드** 연결하고, 서명된 대상 바인딩 의도를 지속하며, Control Plane을 사용할 수 없을 때에도 이미 수락된 로컬 작업을 계속 조정합니다.

## Yogabase가 실행되는 곳

![Yogabase는 표준을 준수하는 모든 클러스터에 하나의 Kubernetes 제품으로 설치되며, 클라우드 오브젝트 스토어, 워크로드 ID, 클러스터 프로비저닝, AWS Marketplace는 선택적 바인딩입니다](assets/yogabase-installation.ko.svg)

하나의 Yogabase 릴리스, 즉 하나의 Helm 차트와 하나의 이미지 제품군은 개발자의 k3d 클러스터부터 Amazon EKS까지 표준을 준수하는 모든 Kubernetes 클러스터에 설치됩니다. 설치본은 자신이 실행되는 클러스터로 식별되며, 이 ID는 등록 시 증명됩니다. Control Plane이 설치된 클러스터는 스스로를 첫 번째 member로 등록하고, 다른 클러스터는 같은 차트를 `member` 모드로 설치해 아웃바운드로 연결합니다. 클라우드 오브젝트 스토어, 워크로드 ID, 클러스터 프로비저닝, AWS Marketplace entitlement는 각각 독립적으로 연결되는 선택적 바인딩입니다. 어느 것도 설치 ID가 아니며, 설치에는 이 중 어느 것도 필요하지 않습니다. 다만 설치에는 `yogabase.io/workload=true` 레이블과 taint가 붙은 노드 풀과 차트 values가 필요하며, 여기에는 카탈로그의 StorageClass, `controlPlane.targetId`, Data Protection 키 암호화 키를 담은 Secret, 그리고 OIDC issuer 또는 시트 claim token을 담은 Secret을 통한 Console 로그인이 포함됩니다. 차트는 StorageClass와 노드 zone을 찾아내지 않으므로 카탈로그는 values에서 둘 다 지정하며, 클러스터가 등록된 뒤에는 member의 Agent가 클러스터의 StorageClass와 노드 zone을 Control Plane에 보고합니다. AWS Marketplace 등록 상품은 같은 차트와 이미지의 선택적 배포 경로 중 하나이고, 해당 바인딩이 구성되지 않는 한 entitlement 게이트와 계량은 휴면 상태로 남습니다. 이 배포 경로는 아직 릴리스 적격성 검증을 통과하지 않았습니다.

## Console 경험

![데모 프로젝트의 Yogabase Console Get started 페이지](assets/yogabase-console-get-started.png)

_Console의 Get started 페이지를 실제로 캡처한 이미지입니다. 2026-09-22에 제품 자체의 브라우저 테스트 하네스에서 1440 px 너비의 라이트 모드로, 데모 데이터(프로젝트 "Arena", 등록된 로컬 클러스터에 있는 그 기본 환경, 하네스가 정상으로 표시한 데이터베이스)를 사용해 촬영했으며, 고객 설치본이나 실시간 상태가 아닙니다. 개발자는 로그인한 뒤 이 화면에서 시작합니다. 이 페이지는 이후(2026-10-22) 네 단계로 이어지는 하나의 선형 경로, 즉 데이터베이스 추가, 기능 선택, 클라이언트 연결, 빌드와 릴리스로 다시 설계되었습니다. 왼쪽 메뉴는 Console을 Core, Extended, Enterprise, Operate로 묶으며, Enterprise와 Operate는 처음에 접혀 있습니다._

3단계 **Connect a client**는 게이트웨이 origin을 **Copy gateway origin**과 함께 보여 주며(공개된 사실이지 자격 증명이 아닙니다), .NET, Unity, TypeScript(Node)용으로 복사할 수 있는 스니펫을 제공합니다. 환경마다 publishable key는 하나입니다. 이 키는 환경의 Designer에서 애플리케이션 Authentication을 켤 때, 또는 키가 없는 환경에 처음 배포할 때 만들어지고 그때 정확히 한 번만 표시되며, 그 뒤에는 Console이 SHA-256 체크섬만 보여 주고 키를 다시 보여 줄 수 없습니다. 빌드를 배포해도 키는 그대로 유지되므로(2026-11-17부터) 이 키와 함께 출하한 클라이언트는 배포가 바뀌어도 고칠 필요가 없고, Authentication을 껐다가 다시 켜면 키가 교체됩니다. 애플리케이션이 아니라 도구를 위한 개발자 토큰은 프로젝트의 Settings 페이지에서 발급되며, 한 번만 표시되고 폐기할 수 있습니다. 함수는 Console의 Lambda 편집기에서 작성하고 배포하며(**New function**, 템플릿, **Continue to editor**, **Deploy**) id와 버전으로 호출합니다. Invocations 페이지에 호출 결과가 나열되며, 함수 로그는 Console에서 볼 수 없습니다. 스케줄은 Console에서 만듭니다(**Schedules and jobs**, **New schedule…**). 지속형 job은 애플리케이션 코드가 SDK의 Jobs API로 제출하며, 2026-10-31부터는 Console에서도 제출할 수 있습니다. Console의 Durable jobs 패널이 job을 나열하며, 제출은 **Submit a job**으로 합니다. 호스팅 서버 빌드는 Console에서 업로드하고(**Upload a build**: ZIP, 이름, 버전, 실행 파일, `game=7777/udp` 같은 포트), 검사하고, 배포하고, 용량을 기록합니다. 이후 클라이언트가 SDK의 Servers API로 서버를 시작해 주소와 포트를 읽으며, Console의 Instances 페이지에서 이를 중지할 수 있습니다. 각 단계의 클라이언트 호출은 [자체 호스팅 설치에 클라이언트 연결하기](#자체-호스팅-설치에-클라이언트-연결하기)에 있습니다.

## 아키텍처 작동 방식

![Yogabase Control Plane 및 member 아키텍처](assets/yogabase-architecture.ko.svg)

승인은 설치본의 승인 정책을 따르며(기본값은 제출 시 승인), Provisioner는 선택적 프로비저닝 바인딩이 활성화된 경우에만 존재합니다.

로컬 actuator는 의도적으로 종속적입니다. Yogabase 소유 Kubernetes 워크로드를 쓰는 유일한 구성 요소이지만, Control Plane이 서명하고 허용 목록에 올린 의도만을 결정론적 리소스로 변환할 수 있습니다. 임의의 Secret을 읽거나 Pod에서 명령을 실행하거나 관리 정책을 생성하지 않습니다.

### 클라우드 및 대상 ID

설치 ID는 Yogabase가 설치된 Kubernetes 클러스터이며 등록 시 증명됩니다. Console 드롭다운이나 클라이언트 API 매개변수가 아닙니다. 클라우드 오브젝트 스토어, 워크로드 ID, 클러스터 프로비저닝은 각각 독립적으로 연결되는 선택적 바인딩이며, 클라우드 공급자는 그런 바인딩의 공급업체를 가리킬 뿐 설치본을 가리키지 않습니다. 각 member의 클러스터 ID는 등록 시 증명됩니다. 프로비저닝을 사용할 때는 Pulumi .NET 프로그램과 함께 .NET `ICloudProvisioner` 경계 뒤에 유지됩니다. Yogabase를 설치하거나 운영하는 데 프로비저닝이 필요하지는 않으며, 제품은 하나의 공급자 중립 Control Plane과 하나의 Helm 차트를 유지합니다.

Console 로그인은 설치본이 명명된 Console 시트와 외부 OIDC 공급자 중에서 선택하며, 선택적으로 AWS IAM Identity Center 사전 설정을 사용할 수 있습니다. Console ID는 애플리케이션 호출이나 SDK 호출을 인증하지 않습니다.

### 데이터베이스 작업

Core는 선택된 Kubernetes 클러스터에서 논리적 YugabyteDB 데이터베이스 서비스를 관리합니다. YSQL 우선 데이터베이스 수명 주기, 상태/토폴로지 가시성, 명시적 RF1/RF3/RF5 토폴로지 선택, 보호된 scale-out, 컴퓨트 크기 조정, 스토리지 확장, 허용 목록 기반 패치 업그레이드, 안전한 삭제, 유지된 PVC, 진단 및 민감 정보가 제거된 지원 번들을 지원합니다. Console은 각 데이터베이스에서 논리 암호화 백업과, 새 대상 또는 비어 있는 대상으로의 복원도 내구성 있는 작업으로 제공하지만, 둘 다 아직 실제 환경 적격성 검증을 통과하지 않았습니다.

모든 변경은 내구성 있는 작업으로 설계됩니다.

1. Yogabase가 요청한 정확한 변경의 미리보기를 생성합니다.
2. 요청은 현재 리소스 revision 및 idempotency key와 대조하여 검사됩니다.
3. 변경이 대기해야 하는지는 설치본의 승인 정책이 결정합니다. 기본 제공 정책은 제출 시 설치 정책으로 승인하며, 독립(four-eyes) 승인은 Enterprise 계층에서 선택하는 옵션입니다.
4. 수락된 작업은 감사 가능하고 복구 가능하며, 꾸며 낸 상태가 아닌 제한된 관찰 사실을 보고합니다.

어떤 클라이언트 SDK 계약도 SQL을 전달하지 않습니다. Console은 개발자 DDL과 DML을 Table Editor, SQL Editor, Migrations 페이지에서만 실행하며, `schema-runner` 역할이 환경의 스키마 ID로 실행하고 모든 쓰기를 digest에 바인딩된 migration으로 기록합니다. Lambda 자체 코드는 서버 측에서 프로젝트 데이터베이스에 접근합니다. Yogabase는 엔진 내부 토폴로지를 클라이언트 계약으로 노출하거나, 원격 셸 접근, `pods/exec` 워크플로, peer gossip 또는 대체 Control Plane을 제공하지 않습니다. YCQL, 자동 scale-in, PITR, 다운그레이드, 교차 클러스터 데이터베이스 배포는 현재 Core 범위 밖입니다.

### 작업 중 일어나는 일

![Yogabase 내구성 작업 흐름](assets/yogabase-operation-flow.ko.svg)

### 보안 경계

YSQL 트래픽은 인증서 기반이며 fail-closed입니다. 노드 간 및 클라이언트-서버 TLS가 필수이고, 클라이언트 인증서 ID는 명시적으로 허용 목록에 등록됩니다. Secret 값은 브라우저 상태, 리소스 상태, 로그, 감사 기록, Pulumi 출력 또는 지원 번들에 속하지 않습니다.

제품은 공개 Kubernetes API를 의도적으로 작게 유지합니다. `YogaDatabase`, `YogaDatabaseOperation`, `YogaApplicationRuntime`, `YogaValkey`, `YogaRobustMQCluster`입니다. 이 리소스는 Control Plane의 대체물이 아니라, 서명된 desired-state 입력과 제한된 로컬 관찰입니다.

### Direct 및 GitOps 사용

Yogabase를 통한 Direct 운영이 권위 있습니다. GitOps 지원은 고객의 자체 로컬 Git 워크플로를 위해 결정론적 YAML과 diff를 내보냅니다. Yogabase는 브랜치를 push하거나 pull request를 만들거나 고객 저장소에 쓰지 않습니다.

## 커스텀 빌드 전달과 Kubernetes

![Yogabase Control Plane을 통한 커스텀 빌드 전달](assets/custom-build-delivery-flow.ko.svg)

커스텀 빌드는 Kubernetes 또는 클라우드 자격 증명을 받지 않고 권위 있는 Control Plane을 통해
Kubernetes에 도달합니다. 개발자는 Console 업로드 페이지에서, 또는 프로젝트 범위의 `ybt_` 개발자
토큰으로 `yogabase build upload`, .NET `YogabaseBuildsClient`, Unity Editor의 Publish Server 창을
통해 아카이브 하나를 업로드하며, manifest, SBOM, 스캔을 직접 준비하지 않아도 됩니다. Control
Plane의 Builds 수집은 아카이브를 준비하고, 아카이브와 선언된 경우 이름, 버전, 포트로 서비스
레이아웃과 분리된 manifest를 도출합니다. member의 격리된 `artifact-admission` Job은 CycloneDX
인벤토리를 도출하고, digest로 고정된 OSV 스냅샷을 기준으로 OSV-Scanner matcher의 C# 포트로 스캔한
뒤, manifest, 인벤토리, 스캔 결과를 설치본의 admission 키로 서명합니다. 거부된 빌드는 실패한 필드,
또는 CVE, 패키지, 버전, 수정 버전을 밝힙니다. admission을 통과한 빌드는 설치본의 승인 정책 아래
runtime 명령으로 릴리스되고, 서명된 의도가 아웃바운드 상호 TLS fleet 채널을 통해 member의 종속 로컬
actuator로 전달되며, 이 actuator만 Kubernetes 워크로드를 조정합니다.

별도로 구성하는 Delivery 클라이언트는 CI 경로입니다. 수명이 짧은 워크로드 OIDC 토큰으로 TLS 전용
`/api/v1/delivery` 호스트를 호출하며, 차트는 이 호스트를 기본적으로 꺼 둡니다
(`controlPlane.delivery.enabled: false`). 승인된 템플릿 조회, 환경 및 변경 불가능한 아티팩트
admission의 preview/submit, release, promotion, rollback, 환경 decommission, 멈춘 작업의 abandon을
수행하고, 제한된 polling 또는 SSE로 내구성 있는 작업을 추적할 수 있습니다. 아티팩트 제출에는 자격
증명이 없는 공급자 네이티브 locator와 bundle, manifest, SBOM, scan evidence의 정확한 digest만
포함됩니다.

이제 서버는 실행 중인 빌드가 health/readiness를 보고하고 reservation/allocation을 받으며
shutdown 시 drain할 수 있는 버전이 지정된 runtime-host 계약을 제공합니다
(`contracts/yogabase-runtime-host-v1.openapi.json`). 워크로드가 실제로 호출하는 경로, 즉 자신의 Pod에 있는
loopback relay의 경로는 두 번째 문서 `contracts/yogabase-runtime-host-self-v1.openapi.json`(2026-10-20
미러링)이 설명하며, runtime-host 테스트가 클라이언트를 이 문서에 맞춰 고정합니다.
`Yogabase.Yogabase.RuntimeHost` 패키지는
Apache-2.0에 따라 Agones의 클라이언트 루프 형태를 충실히 변형한 C# 파생물로 그 워크로드
측을 구현합니다. 자세한 내용은 [`docs/REFERENCE_REVIEW.md`](docs/REFERENCE_REVIEW.md) 및
[`docs/UNITY_DEDICATED_SERVER.md`](docs/UNITY_DEDICATED_SERVER.md)를 참조하세요. PlayFlow,
Firebase, Supabase 및 Nakama .NET/Unity 클라이언트는 클라이언트 수명 주기, 세션, 취소,
polling, event stream 및 플랫폼 사용성을 개선하기 위한 참고 자료로만 남습니다.
`Yogabase.Lambda`는 Nakama Plus runtime-module API의 형태를 Apache-2.0에 따라 C#으로 채택하고
그 라이선스를 패키지에 포함합니다. [`docs/REFERENCE_REVIEW.md`](docs/REFERENCE_REVIEW.md)를
참조하세요.

## 애플리케이션 런타임 및 SDK 경계

Yogabase는 승인된 애플리케이션 작업을 위한 클러스터 로컬 애플리케이션 게이트웨이를 노출할 수 있습니다. 이 SDK가 구현하는 경계는 다음과 같습니다.

- Bootstrap은 Secret이 아닌 프로젝트 바인딩 REST, ID 및 별도 배포된 realtime 엔드포인트 구성을 반환합니다.
- 인증은 회원가입, 로그인/로그아웃, 이메일 확인, 비밀번호 재설정, MFA 및 복구 코드, 외부 ID 콜백과 함께 PKCE authorization code 및 순환 refresh token을 지원합니다. SDK에는 기밀 클라이언트 자격 증명이 포함되지 않습니다.
- **Data API는 모든 애플리케이션 클라이언트에 있습니다.** 클라이언트는 로그인한 사용자로서 row-level security 아래에서 `POST /v1/data/{table}/select|insert|upsert|update|delete`로 프로젝트 테이블의 행을 조회, 삽입, upsert, 수정, 삭제하며, bootstrap의 요청 전용 `data-rest` 행이 제공 중이라고 말하는 곳에서만 사용할 수 있습니다. 게이트웨이는 2026-09-23부터 이를 제공하고 여기에 미러링된 계약이 이를 선언하므로(`x-yogabase-data-api`가 한도와 거절 코드를 기술하며, 이름이 붙은 `413 data_request_too_large`도 그중 하나입니다), 그 계약에서 생성되는 TypeScript, Python, Java, Dart 클라이언트가 이 표면을 포함하고, 작성된 .NET 클라이언트도 2026-10-20부터 이를 제공합니다(`yogabase.Data`; `X-Yogabase-Accept-Capabilities`에 `data-rest`를 명시하고, 보내기 전에 계약의 한도를 확인합니다). Lambda 안에서는 `Yogabase.Lambda`가 런타임의 타입 지정 데이터 API(`context.Data`: 같은 작업과 데이터베이스 함수 호출이며, Lambda identity로, 또는 `AsCaller()`로 로그인한 호출자로서 row-level security 아래에서 실행합니다)와 호출자 범위 연결을 감쌉니다. Entity Framework Core는 서버 측에만 두며, 이 저장소의 어떤 패키지도 EF 코드나 모델을 포함하지 않습니다. 여기의 어떤 패키지도 실제 설치에 대해 Data API를 호출한 적이 없으며, .NET Data 클라이언트와 Lambda 래퍼는 제품의 Data API 경로 코드와 엔진을 상대로 in-process로 실행되었습니다.
- 스토리지는 매개되며 digest 및 idempotency에 바인딩되고, 공급자 자격 증명이나 서명된 URL을 반환하지 않습니다.
- Stateless Functions는 제한된 공개 계약으로 정확히 등록된 버전을 호출합니다. payload는 base64 인코딩 전 최대 1 MiB이며 인라인으로 보내든 객체 참조가 가리키는 객체로 보내든 같고, 정확히 그 크기까지 허용됩니다. 한도를 넘는 요청은 `413 payload_too_large`로 거절되며 문제 문서가 `limitBytes`와 `maxBodyBytes`를 명시하고, .NET 클라이언트는 두 값을 `YogabaseApiException`에 담습니다. actor 호출, workflow 시작, workflow 취소 경로는 각자의 한도인 480 KiB를 넘는 요청을 같은 문제 문서로 거절하고, Data API는 한도를 넘는 요청을 `413 data_request_too_large`로 거절합니다. 생성된 TypeScript, Python, Java 클라이언트는 각 경로에 대해 문제 문서의 `code`, `limitBytes`, `maxBodyBytes`를 해석하며, 각 스위트에 이를 확인하는 테스트가 있습니다.
- **지속형 Jobs**(2026-10-03부터 계약에 포함): 로그인한 사용자가 배포된 stateless function의 실행을 제출하고, 조회하고, 취소하고, 결과를 가져옵니다. 경로는 `/v1/projects/{projectId}/jobs`이며 프로젝트 토큰의 `lambda.invoke` 범위 뒤에 있습니다. job type은 배포된 function의 id이고 job은 제출한 사용자의 것입니다. 제출은 사용자와 키 단위로 멱등합니다(키는 헤더가 아니라 요청 본문의 멤버이며, 같은 요청을 다시 보내면 이미 만든 job이 돌아오고 그 키로 다른 요청을 보내면 `409 job_idempotency_conflict`입니다). 결과에는 `X-Yogabase-Content-Sha256`이 붙습니다. 제품의 클라이언트 OpenAPI 문서는 이 경로를 설명하므로(`x-yogabase-jobs`), Kiota가 TypeScript, Python, Java, Dart용 요청 빌더를 생성합니다. 각 언어의 Jobs 클라이언트는 생성된 빌더가 담지 못하는 것, 즉 엄격한 응답 검사, 결과 경로의 digest 헤더, 전송 전에 확인하는 한도를 담기 위해 그 위에 작성된 채로 남습니다. Java와 Dart 클라이언트는 모든 요청을 생성된 빌더로 만들어 Kiota 요청 어댑터로 보내고, TypeScript와 Python 클라이언트는 독립형으로 남되 각 요청을 두 방식으로 만들어 메서드, URL, 헤더, 본문을 비교하는 테스트로 생성된 빌더에 묶여 있으며, .NET 클라이언트에는 생성된 코드가 없으므로 `ContractOperationParityTests`가 작업을 실제로 보내 첫 요청을 계약의 메서드와 경로와 비교합니다. `ContractLimitsAndCodesTests`는 계약의 한도, 상태, 거절 코드를 모든 클라이언트의 상수와 비교합니다. 2026-10-03에는 .NET, TypeScript, Python, Java Jobs 클라이언트를 각각 제품의 실제 Jobs 경로 코드(`MapYogabaseJobs`와 그 인가 정책, 게이트웨이 요청 본문 정책, 결과 스트리밍; 그날 기준 제품의 경로 코드로 빌드하여 제품의 인메모리 ledger 테스트 대역과 스텁 결과 리더 위에서 루프백 프로세스 내부로 호스팅했으므로 객체 저장소, 엔진 SQL, 실제 설치는 포함하지 않음)에 대해서도 실행하여 종단 간 검사 25, 26, 24, 24개를 통과했습니다. 여기에는 재생과 409, 422, 404, 403, 502 거절, 정확히 1 MiB인 payload, digest가 있는 300 KB 결과, Jobs 및 invoke 경로의 실제 413 문제 문서가 포함됩니다. 하네스는 제품의 코드를 참조하며 이 저장소에 포함되지 않습니다. 구현은 .NET `yogabase.Jobs`, TypeScript `YogabaseJobsClient`, Python `AsyncJobsClient`, Java `YogabaseJobsClient`(`YogabaseApplicationClient.jobs`로도 얻음), Dart `YogabaseJobsClient`이며, Dart 구현은 타입이 있는 전송이 응답 헤더를 읽을 수 없으므로 결과 digest를 확인할 수 없습니다. .NET 클라이언트의 Unity 빌드는 .NET 구현을 그대로 포함합니다.
- **Schedules**(2026-10-03부터 계약에 포함; 이 경로는 문서가 설명하기 전부터 제공되고 인수 테스트를 거쳤으며, 문서는 같은 날 더 엄격하게 다듬어졌습니다): 로그인한 사용자가 배포된 stateless function 버전의 반복(`timeZone` 기준 `cron`) 또는 일회성(`oneShotAtUtc`) 스케줄을 `/v1/projects/{projectId}/schedules/{scheduleId}`로 만들고, 바꾸고, 조회하고, 삭제하고, 한 번 실행합니다. 같은 `lambda.invoke` 범위 뒤에 있으며 스케줄은 만든 사용자의 것입니다(다른 사용자의 스케줄은 본문 없는 404이고 그 수정은 403입니다). 생성은 `If-None-Match: *`(201), 수정은 마지막으로 읽은 ETag를 담은 `If-Match`(200)를 보내며, 삭제(204)와 수동 실행인 `POST …/trigger`(`{idempotencyKey, deadline}`; 같은 버전에 같은 키는 같은 호출을 돌려주며 202)도 `If-Match`가 필요합니다. ETag에는 스케줄러가 실행하면서 함께 올리는 버전이 들어 있으므로, 오래 들고 있던 클라이언트는 스케줄을 다시 읽어야 하며, 오래된 선행 조건은 412, 빠진 선행 조건은 428입니다. payload는 최대 1 MiB이며(`413 schedule_payload_too_large`), 그 밖의 거절은 고정된 제목만 있고 코드가 없는 문제 문서이거나 본문이 없고, 각 클라이언트는 이를 상태로 이름 붙입니다(`precondition_failed`, `precondition_required`, `not_found`, `conflict`, `forbidden`, `unsupported_media_type`, `request_failed`). 쓰기는 스케줄 id를 하나의 규칙 `^[A-Za-z0-9][A-Za-z0-9._~:-]{0,127}$`에 묶습니다. id는 URL 경로의 한 세그먼트이기 때문입니다. 모든 클라이언트는 생성과 수정을 보내기 전에 이 규칙으로 검사하며, 규칙이 생기기 전에 다른 id로 만든 스케줄은 읽기, 실행, 삭제에서 여전히 그 id로(퍼센트 인코딩하여) 찾을 수 있으므로 이 세 가지는 이전 검사를 그대로 쓰고, 그런 스케줄은 삭제한 뒤 다시 만들어야만 바꿀 수 있습니다. 두 정책은 모두 필수이며(하나라도 빠진 요청은 멤버 이름을 밝히는 400입니다), `concurrencyPolicy`는 이전 발생이 끝나지 않았는데 새 발생이 도래했을 때 스케줄러가 하는 일을 정합니다. `Forbid`는 새 발생을 건너뛰고, `Replace`는 아직 큐에 있는 이전 발생을 끝내고 새 발생을 시작하되 실행 중인 발생이 있으면 건너뜁니다(실행 중인 Lambda는 멈출 수 없기 때문입니다). 건너뛴 발생은 미뤄지지 않고 사라지며, 수동 실행은 발생이 아니므로 이 정책의 영향을 받지 않습니다. 함수 버전이 더 이상 승인되지 않은 스케줄의 수동 실행은 그 스케줄의 쓰기와 마찬가지로 409입니다. 이 변경 이전의 제품 빌드는 정책과 무관하게 모든 발생을 시작하고, 그 수동 실행에 503으로 답하며, `/`가 들어간 id만 400으로 거절합니다. 클라이언트는 .NET `yogabase.Schedules`, TypeScript `YogabaseSchedulesClient`, Python `AsyncSchedulesClient`, Java `YogabaseSchedulesClient`(`YogabaseApplicationClient.schedules`로도 얻음), Dart `YogabaseSchedulesClient`이며 Jobs 클라이언트와 같은 방식으로 생성된 빌더에 연결됩니다. 2026-10-03에는 앞의 네 클라이언트를 제품의 실제 스케줄 경로 코드(`MapYogabaseSchedules`; 그날 기준 제품의 경로 코드로 빌드하여 제품의 인메모리 스케줄 저장소 테스트 대역 위에서 호스팅했으므로 실제 저장소와 실제 설치는 포함하지 않음)에 대해 실행하여 종단 간 검사 36, 41, 36, 36개를 통과했습니다. 여기에는 생성, 수정, 삭제, 실행의 선행 조건, 다른 사용자 스케줄의 404와 403, 모든 거절 상태, 정확히 1 MiB인 payload, 실제 413 문제 문서, 큐가 이미 가진 실행 키, 더 이상 승인되지 않은 function 버전이 포함됩니다. 이 실행은 id 규칙, 동시성 정책 적용, 수동 실행의 409보다 앞선 것이며 고정된 계약 기준의 제품에 대해서는 다시 실행하지 않았습니다. Dart 클라이언트는 타입이 있는 전송이 응답 헤더를 읽을 수 없으므로 ETag를 응답 본문에서 만듭니다.
- Actor Lambdas는 버전이 지정된 프로젝트 로컬 인스턴스 하나를 대상으로 하며, Workflow Lambdas는 변경 불가능한 정의 버전 하나를 시작하고 v1 cancel 작업만 노출합니다.
- Realtime은 별도로 반환된 SignalR origin을 사용하여 topic subscribe/unsubscribe, 서명된 Lambda binding 호출, Lambda가 topic에 게시하거나 로그인한 사용자 한 명에게 보내는 이벤트, at-least-once 완료 이벤트를 제공합니다. 작성된 .NET 클라이언트는 완료 이벤트를 `eventId`로 중복 제거합니다. JSON이 기본 Hub 프로토콜로 유지됩니다. 작성된 .NET 클라이언트는 각 이벤트의 payload를 타입이 지정된 `JsonElement` 옆에 원시 JSON 텍스트(`PayloadJson`)로도 제공하며, bootstrap의 요청 전용 `realtime-presence` 행이 사용 가능하면 presence도 제공합니다. 즉, 로그인한 subject를 topic에서 추적하거나 추적을 해제하고, topic에 있는 subject 목록을 읽고, join/leave 이벤트를 받습니다. 세션이 끝난 연결은 게이트웨이가 다음 hub 호출에서, 그렇지 않으면 30초 안에 오류 `invalid_token: The session of this connection has ended.`를 담고 재연결을 허용하지 않는 SignalR close 메시지로 닫으며, 그 세션의 토큰으로 다시 연결하면 `401 invalid_token`으로 거절됩니다. .NET 클라이언트는 둘 다 `YogabaseRealtimeErrors.SessionEnded`를 담은 `YogabaseApiException`으로 알리고(닫힐 때 대기 중이던 호출도 이 예외를 던짐), 그 닫힘 뒤에는 다시 연결하지 않고, 그 거절에서 재연결을 멈추며, 그 예외로 `Realtime.Closed`를 발생시킵니다.
- 게임 서버: 로그인한 플레이어는 `/v1/servers/*`를 통해 호스팅 서비스의 Ready 인스턴스 하나를 할당받고, 자신의 환경에 속한 인스턴스를 목록 조회 및 단건 조회하며, 자신의 할당을 해제할 수 있습니다(`stop`은 인스턴스를 삭제하지 않습니다). 할당은 해당 인스턴스 노드에 대해 설치본이 광고하는 주소와 member가 관찰한 포트를 반환합니다. 2026-10-31부터 각 인스턴스는 그 주소를 선택적 멤버 `address`로도 담습니다(주소를 관찰한 member가 없으면 빈 값이 아니라 생략됩니다). 타입이 지정된 `addresses` 목록은 이 표면에서 보내지 않습니다(.NET 클라이언트의 해당 멤버는 obsolete입니다). 게이트웨이는 각 호출을 Control Plane으로 중계하며, 2026-11-17부터는 호출이 대기열에 들어가는 즉시 전달합니다(그 전에는 클러스터 에이전트의 다음 폴링까지 약 5초를 기다렸습니다). Control Plane이 20초 안에 답하지 않은 호출은 `504 server_unavailable`, 이미 256개의 호출이 기다리는 중에 도착한 호출은 `429 server_unavailable`, relay 자체가 거절한 호출은 `503 server_unavailable`로 거절되며, 계약은 세 가지를 모든 경로에 선언합니다. 클라이언트는 모두 재시도할 수 있습니다. 시작 요청은 `idempotencyKey`를 담을 수 있으며(2026-11-26), 같은 키로 같은 시작을 재시도하면 같은 서버를 받고 다른 시작에 같은 키를 쓰면 `409 server_idempotency_conflict`입니다. 목록은 인스턴스 200개와 65536바이트로 제한되며, 잘렸을 때는 `X-Yogabase-List-Truncated: true`로 알립니다(.NET `YogabaseServerList.Truncated`; TypeScript는 Kiota의 headers-inspection 옵션으로 읽습니다).

클라이언트는 공급자 중립적이고 shard를 인식하지 않습니다. 클라우드 선택기, 클라우드 자격 증명, Kubernetes ID, TServer 주소, tablet/shard 식별자, shard key, 물리적 배치 맵 또는 토폴로지 생성을 받지 않습니다. YugabyteDB가 내부 라우팅과 배치를 소유합니다. Yogabase는 또 다른 데이터 경로 라우터를 도입하지 않고 제한된 상태 및 용량 사실을 관찰합니다.

SDK는 범용 사용자용 Control Plane 관리 API, 인프라 프로비저닝, fleet 명령, Kubernetes CRD, 승인 변경, 원격 셸, `pods/exec`, 일반 알림, 분석, GameSessions 및 공급자 자격 증명을 의도적으로 제외합니다. 유일한 Control Plane 표면은 위에서 설명한 워크로드 인증 Delivery v1 계약, 개발자 도구(.NET `YogabaseBuildsClient` 또는 Unity Editor 게시 도구)가 프로젝트 범위의 `ybt_` 개발자 토큰으로 호출하는 Builds v1 빌드 수집 계약, 그리고 호스팅된 워크로드가 Pod 로컬 relay를 거쳐 loopback으로 접근하는 self-scoped Runtime Host v1 계약입니다. 마지막 계약은 애플리케이션이나 Delivery 자격 증명을 받지 않으며 워크로드에 allocation 호출을 노출하지 않습니다.

이 표면은 2026-09-17에 바뀌었습니다. 제품은 다음 각 항목을 구현했고, 미러링된 계약에 속하는 항목은 그 계약에 반영되어 있습니다. 각 항목에 이 패키지들이 그것을 어떻게 다루는지 적었습니다.

- Builds로 업로드하는 Lambda는 실행 종류(`Stateless` 또는 `Stateful`)와 realtime ingress/egress binding id를 명시해야 하며, 이를 빠뜨린 업로드는 수집 단계에서 `400 BUILD_LAMBDA_DECLARATION_REQUIRED`로 거부됩니다(builds 계약). `YogabaseBuildsClient`는 요청에 `Lambda`를 설정하면, Unity 게시 도구는 설정이 Lambda 아카이브 게시일 때 이 선언을 보내며, 서버 업로드는 이 필드를 보내지 않습니다. 진입점이 `RegisterLambdas`인 번들은 등록하는 Lambda id도 `registeredLambdaIds`로 명시해야 하며(없으면 `BUILD_LAMBDA_REGISTRATION_REQUIRED`로 거부되고, 단일 함수 번들에 보내면 거부됨), 두 도구 모두 등록 번들에만 이 필드를 보냅니다.
- Lambda가 해당 함수 버전에서 선언하지 않은 topic으로 realtime 게시를 하면 `403 realtime_binding_not_declared`로 거부됩니다(Lambda runtime API이며, 미러링된 계약 중 어느 것도 이를 기술하지 않습니다). `Yogabase.Lambda`는 이를 상태 403과 해당 코드를 가진 `LambdaApiException`으로 드러냅니다.
- runtime-host assignments 페이지는 추가형(additive) `headState`와 `headSequence`를 담습니다(runtime-host 계약). 이 저장소의 .NET runtime-host 클라이언트와 Unity runtime-host 패키지는 Control Plane이 이를 명시할 때 읽으며(이 필드가 없거나 계약 범위를 벗어난 값이면 head가 없는 것으로 읽습니다), `ReadCurrentStateAsync`는 현재 상태를 한 번의 읽기로 답하고 head가 없는 Control Plane에서는 스트림 끝까지 페이지를 넘겨 답합니다.
- 클라이언트 bootstrap은 `X-Yogabase-Accept-Capabilities`에 `realtime-presence`를 명시한 클라이언트에게만 해당 행을 추가하고, realtime Hub에는 `TrackPresence`, `UntrackPresence`, `GetPresence`가 추가되었습니다(애플리케이션 계약). .NET 클라이언트는 이 행을 요청하고 세 호출과 `presence` 이벤트를 모두 구현합니다. 다른 언어에는 realtime 클라이언트가 없습니다.
- 게임 서버 allocation의 `host`는 노드 내부 주소가 아니라, Agones와 같은 방식으로 고른 해당 인스턴스 노드의 설치본 광고 주소입니다. 인스턴스의 타입 지정 `address`는 2026-10-31에 뒤따랐고 미러링된 계약에 들어 있습니다. 같은 host이며, 주소를 관찰한 member가 없으면 생략됩니다. `addresses` 목록과 포트별 쌍은 이 표면에서 보내지 않습니다. 2026-11-25부터 계약이 그렇게 명시하므로 .NET 클라이언트는 `Address`를 읽고, `Addresses` 멤버와 포트별 `Address`는 obsolete이며 Yogabase를 상대로는 항상 null입니다. TypeScript 클라이언트는 2026-11-01에 `address`를 포함해 다시 생성되었으며, 동결된 Python, Java, Dart 트리는 이를 추가 데이터로 보관합니다.

## 기능 상태

Yogabase는 서명된 관찰과 릴리스에 고정된 증거를 통해 모듈 및 프로토콜 가용성을 보고합니다. 구성만으로 성공적인 배포로 간주하지 않습니다. 기능 게이트는 통과한 로컬 conformance 증거(k3d 실행 및 in-process 리허설)로 열리며, 실제 클라우드 실행은 전제 조건이 아니라 후속 검증입니다.

| 영역 | 현재 경계 |
|---|---|
| Core | 주 제품 범위입니다. 설치본의 승인 정책 아래에서 내구성 있는 작업으로 수행되는 관리형 YugabyteDB/YSQL 작업입니다(기본값은 제출 시 승인이며, four-eyes 승인은 Enterprise 옵션입니다). |
| 애플리케이션 모듈 | Authentication, Storage, Realtime(SignalR), Remote Config는 차트에서 활성화된 상태로 제공됩니다. Realtime에는 Authentication이 필요하며, Storage는 오브젝트 스토어가 연결될 때까지 오브젝트 스토어를 기다리는 상태로 보고합니다. |
| YB Lambda(이전 명칭 Extended) | Stateless Functions, Actor Lambdas, Workflow Lambdas, Dynamic Code, sandbox, Scheduler/Jobs, consumer trigger, 그리고 호스팅된 자체 포함(self-contained) 서비스를 다루며, 선택적으로 Orleans, SignalR, Redis(Valkey), Kafka, RabbitMQ/AMQP(RobustMQ) API를 제공합니다. 이 기능들은 차트에서 활성화된 상태로 제공되며, 컴파일된 증거 게이트 뒤에 있는 기능(호스팅 서비스, runtime host, consumer 및 consumer trigger, Lambda의 Valkey 및 RobustMQ API)은 로컬 증거(in-process 리허설 및 k3d conformance 실행)로 적격성이 확인되었습니다. Console에서 작성한 함수는 설치본 자체 빌더가 컴파일, 스캔, 서명한 뒤 릴리스합니다. 고객이 제출한 C#을 요청 시 실행하는 별도의 동적 Stateless/Actor Lambda 모듈은 꺼진 상태로 유지되며, RobustMQ AMQP 큐에서 트리거되는 Lambda는 현재 범위 밖입니다. Lambda 측 타입 지정 데이터 API와 Entity Framework Core는 2026-09-23부터 제품에 있으며, 이 저장소의 `Yogabase.Lambda` 래퍼는 타입 지정 데이터 API와 호출자 범위 연결을 감싸고 Entity Framework Core는 번들에 맡깁니다. Console은 YB Lambda를 Authentication, Storage, Realtime, Remote Config, Valkey, RobustMQ와 함께 Extended 계층으로 묶습니다. |
| Valkey | Yogabase 소유 C# reconciler를 사용합니다. 수명 주기, Job으로 실행되는 승격, Redis 프로토콜 의미론은 로컬 conformance 증거로 적격성이 확인되었고, 프로젝트별 ACL ID로 TLS를 통해 Lambda가 직접 접근하는 경로도 마찬가지입니다. 실제 클라우드 실행은 후속 검증으로 남아 있습니다. |
| RobustMQ | 제한된 Yogabase 소유 C# 수명 주기 포트를 사용합니다. 수명 주기와 인증된 MQTT는 로컬 증거로 적격성이 확인되었고, 게이트웨이를 거친 MQTT/Kafka/AMQP Lambda 게시와 Kafka consumer trigger도 마찬가지입니다. 네이티브 Kafka 및 AMQP 클라이언트 TLS와, 브로커에 직접 접속하는 임의의 외부 Kafka 또는 AMQP 클라이언트는 적격성이 확인되지 않았습니다. |
| Enterprise | 독립(four-eyes) 승인은 설치본이 선택하는 Enterprise 계층 정책입니다. Console의 Enterprise 그룹은 Audit, Approvals, Authorizations, database SWE assurance tiers, Migrations, Backup을 나열하며 Enterprise 이전 설치본에서는 모든 행을 잠그지만, 감사 기록, 스키마 migration, 데이터베이스 백업 작업은 모든 계층에 존재합니다. database assurance tiers는 어떤 계층에도 구현되어 있지 않습니다. |

이 README는 제품 아키텍처와 경계를 설명합니다. 비활성화되었거나 증거에 의해 제한된 기능이 현재 사용 가능하다는 약속이 아닙니다.

## 패키지

아래 식별자는 각 패키지가 빌드되는 이름입니다. 아직 어느 것도 레지스트리에 올라가 있지 않으며, 이름이 지원 약속을 뜻하지는 않습니다. 버전 `0.3`에서 워크로드 인증 Control Plane Delivery v1 표면과 교차 플랫폼 수명 주기 개선이 추가되었습니다. 그 이후 애플리케이션 계약은 버전 변경 없이 바뀌었습니다. 클라이언트 측 Data API가 제거되었다가(2026-09-08) 계약에 복원되었고(2026-09-23, 생성된 클라이언트만 이를 제공합니다), `/v1/servers/*` 게임 서버 표면이 추가되었으며, 함수 호출 경로에 이름이 붙은 `413 payload_too_large` 거절이 추가되었으며(actor, workflow, Jobs, 스케줄, Data 경로에도 각자의 거절이 추가되었습니다), 2026-10-03에 지속형 Jobs 경로와 스케줄 경로가 계약에 설명되었고, .NET 패키지에 Servers, Builds, 지속형 Jobs 및 Schedules 클라이언트가 추가되었지만 모두 여전히 `0.3.0-preview.1` 버전입니다. 버전 `0.4`는 그 뒤를 잇는 첫 버전입니다. .NET, TypeScript, Python, Dart 클라이언트에 브라우저 없는 비밀번호 로그인이 추가되었고(2026-10-07), Java 패키지도 같은 번호를 씁니다. `0.3.0-preview.1`이라고 적힌 패키지는 이 로그인 이전에 빌드되었으며 로그인이 없습니다. 이후 .NET 클라이언트에는 외부 제공자 로그인이 추가되었고(2026-10-08, 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출), TypeScript, Python, Dart 클라이언트도 `0.4` 버전에서 뒤따랐습니다. 버전 `0.5`(2026-10-20)는 .NET 클라이언트의 Data API 클라이언트와 Java 클라이언트의 비밀번호 및 외부 제공자 로그인입니다. TypeScript, Python, Dart 패키지는 바뀌지 않아 `0.4`에 머뭅니다. `Yogabase.Lambda` `0.2`는 런타임의 타입 지정 데이터 API와 호출자 범위 연결을 감쌉니다.

| 플랫폼 | 위치 | 현재 패키지 ID | 적격성 |
|---|---|---|---|
| .NET | `src/dotnet/Yogabase.Yogabase.Client` | `Yogabase.Yogabase.Client` `0.5.0-preview.1` | 작성된 애플리케이션(비밀번호 로그인과 외부 제공자 로그인; 후자는 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출이며 실제 제공자를 상대로는 실행된 적 없음), PKCE, SignalR, Data API, Delivery, 게임 서버, 지속형 Jobs, Schedules 및 빌드 클라이언트; `netstandard2.1` 및 `net10.0`; fake transport 테스트(2026-10-20에 Linux의 SDK 10.0.402로 클라이언트 테스트 513건과 솔루션 전체 831건이 실행되었고, 건너뛴 live smoke 테스트를 제외하고 모두 통과), 위에서 설명한 제품 경로 코드에 대한 in-process 실행(Data 클라이언트는 2026-10-20), 그리고 live smoke 테스트가 2026-10-10에 로컬 설치를 상대로, 2026-10-12에 공개 게이트웨이 이름을 통해 통과함(로그인, 함수, Storage; realtime 단계는 실행하지 않음); 2026-11-25에 macOS arm64의 SDK 10.0.404로 솔루션 전체 1031건(그중 클라이언트 테스트 599건)이 실행되었고, 건너뛴 live smoke 테스트를 제외하고 모두 통과; 2026-11-26에 로그아웃 시 토큰 폐기, 복구 코드 로그인, MFA 등록 후 세션 갱신, 게임 서버 idempotency key와 목록 잘림 표시를 추가한 뒤 1073건(그중 클라이언트 테스트 641건)이 실행되었고, 건너뛴 live smoke 테스트를 제외하고 모두 통과; 세션의 identity token 검사와 이 추가 사항은 아직 실제 게이트웨이를 상대로 실행된 적 없음 |
| TypeScript | `languages/typescript` | `@yogabase/client` `0.4.0-preview.1` | 생성된 애플리케이션 클라이언트(Jobs, 스케줄, Data 요청 빌더 포함)와 브라우저 없이 비밀번호로, 또는 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출로 외부 제공자를 통해 로그인하는 작성된 `YogabaseSession`(Node 전용; 외부 제공자 경로는 fake fetch 테스트로만 실행했고 실제 제공자를 상대로는 실행된 적 없음), Delivery, Jobs, Schedules 및 storage-key facade; 2026-10-20에 Node 25.9.0(Linux)에서 새로 `npm ci`를 한 뒤 테스트 104건이 실행되어 103건이 통과하고 live smoke 테스트는 건너뜀; 2026-11-25에 Node 25.9.0(macOS arm64)에서 새로 `npm ci`를 한 뒤 테스트 109건이 실행되어 108건이 통과하고 live smoke 테스트는 건너뜀; 2026-11-26에 세션이 사용자 id, 게이트웨이에서의 로그아웃, 복구 코드 로그인을 갖추고 새 계약으로 트리를 다시 생성한 뒤, 같은 설치된 의존성으로 122건이 실행되어 121건이 통과하고 live smoke 테스트는 건너뜀; live smoke 테스트는 2026-10-10에 로컬 설치를 상대로, 2026-10-12에 공개 게이트웨이 이름을 통해 통과함 |
| Python | `languages/python` | `yogabase-client` `0.4.0.dev1`(모듈 `yogabase_client`) | **2026-10-21 동결(사용자가 요청하기 전까지 유지 관리하지 않음).** 아래 사실은 마지막으로 기록된 그대로이며 동결 기간에는 갱신하지 않습니다. 예외가 하나 있습니다. 2026-11-25에 작성된 로그인 코드를 .NET 세션 수정과 같은 수준으로 맞추었고(거절된 refresh는 세션을 끝내며, 쓸 수 없는 토큰 응답은 이름이 붙은 거절이 됩니다), 그날 CPython 3.13.12와 3.12.13(macOS arm64)에서 소스로 테스트 123건이 실행되어 122건이 통과하고 live smoke 테스트는 건너뛰었습니다. 2026-11-26에는 작성된 로그인 코드에 사용자 id, 게이트웨이에서의 로그아웃, 복구 코드 로그인을 더했고, 두 버전 모두에서 테스트 136건 중 135건이 통과하고 live smoke 테스트는 건너뛰었습니다. 생성된 애플리케이션 클라이언트(Jobs, 스케줄, Data 요청 빌더 포함)와 브라우저 없는 비밀번호 로그인 또는 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출로 하는 외부 제공자 로그인(후자는 fake 게이트웨이 테스트로만 실행했고 실제 제공자를 상대로는 실행된 적 없음), 작성된 비동기 Delivery, Jobs, Schedules 및 storage-key facade; 해시로 잠긴 의존성(`requirements.lock`, `build-requirements.lock`)과 정확히 고정된 `setuptools==84.0.0` 백엔드; 자체 HTTP 클라이언트는 플랫폼 인증서 저장소를 신뢰하지만, httpx와 httpcore가 요구하므로 `certifi`는 설치된 채로 남음; 2026-10-20에 잠금 파일로 `--require-hashes` 설치한 환경에서 CPython 3.13.16과 3.12.3(Linux)으로 `-X dev`와 `ResourceWarning`을 오류로 다루는 설정 아래 소스에서 테스트 118건이 실행되어 117건 통과하고 live smoke 테스트는 건너뜀(2026-10-08의 3.13.12와 3.12.13과 같은 결과); 2026-10-07에 잠금 파일로 wheel과 sdist를 빌드했고, 3.13.12에서 깨끗한 가상 환경에 설치한 wheel을 상대로 테스트 111건이 실행됨(`pip check` 깨끗함, 외부 로그인 추가 이후 반복하지 않음); live smoke 테스트는 2026-10-10에 로컬 설치를 상대로, 2026-10-12에 공개 게이트웨이 이름을 통해 통과함; Python 3.12와 3.13만 지원한다고 주장함 |
| Java/JVM | `languages/java` | `io.yogabase:yogabase-client` `0.5.0-preview.1`(패키지 `io.yogabase.client`) | **2026-10-21 동결(사용자가 요청하기 전까지 유지 관리하지 않음).** 아래 사실은 마지막으로 기록된 그대로이며 동결 기간에는 갱신하지 않습니다. 예외가 하나 있습니다. 2026-11-25에 작성된 로그인 코드를 .NET 세션 수정과 같은 수준으로 맞추었고(거절된 refresh는 세션을 끝내며, 쓸 수 없는 토큰 응답은 이름이 붙은 거절이 됩니다), 그날 JDK 21.0.10(macOS arm64)에서 Maven 없이 `javac --release 17`로 컴파일한 main 클래스 검사 여섯 개가 통과했습니다(로그인 검사는 이제 160건). 2026-11-26에는 작성된 로그인 코드에 사용자 id, 게이트웨이에서의 로그아웃, 복구 코드 로그인을 더했고, 같은 방식으로 검사 프로그램 일곱 개가 통과했습니다(새 프로그램 76건). 생성된 애플리케이션/Delivery 클라이언트(Data 요청 빌더 포함)와 작성된 JVM facade: 브라우저 없는 비밀번호 로그인 또는 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출로 하는 외부 제공자 로그인(`YogabaseSignIn`, Kiota 토큰 공급자인 `YogabaseSession`; loopback의 가짜 게이트웨이로만 실행했고 실제 제공자나 설치본을 상대로는 실행된 적 없음), 그리고 Jobs 및 Schedules 클라이언트(둘 다 생성된 요청 빌더 위에 구축); Kotlin/JVM 상호 운용 경로; 2026-10-20에 JDK 21.0.12.1(`--release 17`)과 Maven 3.9.11(Linux)로 `mvn test-compile`과 `mvn package`가 깨끗했고 main-class 검사 여섯 개가 Kiota 1.9.3을 상대로 통과함(storage key, 생성된 표면 26, Delivery, Jobs 336, Schedules 1988, 로그인 120); live 실행 기록 없음 |
| Dart | `languages/dart` | `yogabase_client` `0.4.0-dev.1` | **2026-10-21 동결(사용자가 요청하기 전까지 유지 관리하지 않음).** 아래 사실은 마지막으로 기록된 그대로이며 동결 기간에는 갱신하지 않습니다. 예외가 하나 있습니다. 2026-11-25에 작성된 로그인 코드를 .NET 세션 수정과 같은 수준으로 맞추었고(거절된 refresh는 세션을 끝내며, 쓸 수 없는 토큰 응답은 이름이 붙은 거절이 됩니다), 그날 Dart 3.13.5(macOS arm64)에서 `dart analyze --fatal-infos --fatal-warnings`가 문제를 보고하지 않았고 독립 실행 소스 프로그램 다섯 개가 통과했습니다. 2026-11-26에는 작성된 로그인 코드에 사용자 id, 게이트웨이에서의 로그아웃, 복구 코드 로그인을 더했고, 같은 방식으로 소스 프로그램 여섯 개가 통과했습니다. 실험적 생성 애플리케이션/Delivery 소스(Data 요청 빌더 포함)와 브라우저 없는 비밀번호 로그인(`signInWithPassword`) 또는 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출(`startExternalSignIn`, `completeExternalSignIn`)로 하는 외부 제공자 로그인(후자는 fake 게이트웨이 검사로만 실행했고 실제 제공자를 상대로는 실행된 적 없음), 작성된 Delivery, Jobs, Schedules 및 storage-key facade; Dart VM 전용이며 Flutter web은 아님; 2026-10-20에 Dart 3.13.5(SHA-256을 확인한 Linux x64 아카이브)로 `dart pub get --enforce-lockfile`이 lockfile을 바꾸지 않았고, `dart analyze --fatal-infos --fatal-warnings`가 문제를 보고하지 않았으며, 독립 실행 소스 프로그램 다섯 개(Delivery, Jobs, Schedules, 로그인, Storage)가 통과함(2026-10-08 macOS arm64와 같은 결과; `test`가 lockfile에 없으므로 `package:test` 모음은 없음); Storage 객체 읽기와 쓰기는 애플리케이션 클라이언트가 등록하는 raw-bytes `application/octet-stream` 팩터리 쌍으로 동작함; live smoke 프로그램(비밀번호 로그인, 함수, Storage)은 2026-10-10에 로컬 설치를 상대로, 2026-10-12에 공개 게이트웨이 이름을 통해 통과함; 외부 로그인은 실제 제공자를 상대로 실행된 적 없음 |
| .NET Lambda 컨텍스트 | `src/dotnet/Yogabase.Lambda` | `Yogabase.Lambda` `0.2.0-preview.1` | Lambda 번들을 위한 작성된 런타임 컨텍스트 래퍼: 프로젝트 데이터베이스(`net10.0`에서는 같은 풀을 로그인한 호출자로 연 것도 포함), 런타임의 타입 지정 데이터 API(`Data`: select, insert, upsert, update, delete와 데이터베이스 함수 호출이며, Lambda identity 또는 호출자로 실행), Storage, Users, Realtime(사용자 한 명에게 게시 포함), 호출자, Actor/Workflow/reminder 호출, Valkey 직접 접근과 런타임 `IDistributedCache`, 게이트웨이를 거친 MQTT/Kafka/AMQP 게시, 스트림 읽기와 파티션 선언, 확인 응답을 포함한 내구성 큐 수신, 그리고 타입이 지정된 `yogabase.cdc.v1` 변경 이벤트와 레코드 키 파서; `netstandard2.1` 및 `net10.0`(데이터베이스 핸들은 `net10.0`에서만); Entity Framework Core는 감싸지 않음; 2026-10-20에 fake provider 테스트 235건이 통과했고, 같은 날 데이터 래퍼는 제품의 Data API 엔진을 상대로 in-process로도 실행됨; 실제 설치 증거 없음 |
| .NET runtime host | `src/dotnet/Yogabase.Yogabase.RuntimeHost` | `Yogabase.Yogabase.RuntimeHost` `0.2.1-preview.1` | 작성된 self-scoped runtime-host 클라이언트; `netstandard2.1` 및 `net10.0`; heartbeat 또는 Ready 호출에서 `503 RUNTIME_HOST_INSTANCE_PENDING`을 받으면 거부 응답의 `RetryAfterSeconds`에 따라 호출마다 `StartupPendingBudget`(기본 60초)까지 기다리고, 백그라운드 heartbeat 실패를 `Connect(onHeartbeatFailure)`로 보고함(버전 변경 없이 추가됨); 0.2.0부터 relay의 본문 없는 `413`, `429`, `504` 응답은 JSON 파싱 오류 대신 상태 코드를 담은 `YogabaseRuntimeHostException`으로 던져지고, `IsRetryable`이 pending 거부와 `429`, `504`를 표시함(2026-11-26 relay 계약부터는 `RUNTIME_HOST_UNAVAILABLE`도 표시하며, assignment watch는 이를 보고하지 않고 다시 폴링함); 0.2.1부터 기본 `RequestTimeout`은 relay의 30초 응답 시간 제한에 10초를 더한 값이고(이전에는 10초여서 기본 클라이언트가 relay의 `504`를 받기 전에 취소됨) 로컬 시간 초과는 단순 취소 대신 `YogabaseRuntimeHostException`(상태 0, 코드 `CLIENT_REQUEST_TIMEOUT`, 재시도 가능)으로 던져지며, `WatchAssignmentsAsync`는 문서가 assignments 경로에서 종결로 규정한 거부에서 예외를 던져 끝나고 재시도 가능한 응답과 전송 오류만 다시 시도하며, 1 미만의 `headSequence`는 시퀀스 없음으로 읽고, 거부의 코드는 `code`에서만 읽음(`title` 대체 없음); 이 저장소에서는 fake transport 테스트만 있음 — 이전 사본이 Unity 패키지 0.1.0의 runtime 모듈로서만 실제로 실행됨 |
| Unity 빌드(8.0 계열) | `src/unity/Yogabase.Yogabase.Client.Unity`, `src/unity/Yogabase.Yogabase.RuntimeHost.Unity` | 패키지로 배포하지 않음; 어셈블리 `Yogabase.Yogabase.Client` `0.5.0-preview.1`, `Yogabase.Yogabase.RuntimeHost` `0.3.1-preview.1` | 두 .NET 패키지와 같은 소스를 SignalR 8.0.32와 System.Text.Json 8.0.5(`src/unity/Directory.Packages.props`)에 맞춰 `netstandard2.1`로만 컴파일한 빌드. Unity 6000.5는 자체 8.0 BCL 확장을 바인딩하므로 10.x로 빌드한 플러그인은 CS1705가 됩니다. `UnityBuildTests`가 두 빌드 모두 9.x 이상을 참조하거나 잠그지 않음을 고정하며, 두 빌드는 결정적입니다. Unity 프로젝트는 이를 digest로 잠근 어셈블리로 가져갑니다 |
| Unity | `languages/unity/io.yogabase.runtime-host` | `io.yogabase.runtime-host` `0.3.1-preview.1` | runtime-host 모듈(위의 시작 대기 동작, 한 번의 읽기로 끝나는 페이지 head, relay의 본문 없는 응답에 대한 예외, .NET 0.2.1 계열의 요청 시간 제한 및 assignment watch 처리 포함), `link.xml`, Editor 게시 흐름(`Yogabase ▸ Publish Server`, 미리 빌드한 Lambda 아카이브를 실행 선언 및 `RegisterLambdas` 번들의 `registeredLambdaIds`와 함께 게시하는 기능 포함)을 담은 UPM 패키지; Runtime 폴더와 Editor 스크립트는 Unity 6000.5.7f1 참조 어셈블리 세트에 대해 C# 9로 컴파일되지만, 이 버전을 Unity Editor로 가져온 기록도, 이 버전을 담은 IL2CPP 빌드도, 이 버전으로 실행한 실제 relay 세션도 없으며, Editor에서 게시 창을 실행한 적도 없음. 0.1.0 runtime 모듈은 IL2CPP 전용 서버에서 실제로 실행됨(플랫폼 적격성 참조) |
| .NET 샘플 | `samples/dotnet/Yogabase.ServerPathProbe` | 패키지 아님 | 서버 측 게임 경로(서버 시작, UDP datagram 하나, Lambda 호출, 선택적 realtime 구독)를 Editor 없이 점검하는 진단 도구로, 플레이어 access token은 환경 변수에서만 읽음; 인수, 로그인 컨텍스트, 미리보기 테스트만 있으며 실제 설치에 대해 실행한 적 없음 |

변경 불가능한 애플리케이션 스냅샷은 `contracts/yogabase-client-v1.openapi.json`이며 SHA-256은 `7c783196f711346b119d4c80a97e3e328f8ace77b9bf8d6643b48c0571bd6ed0`입니다. 이 스냅샷은 플레이어 대상 `/v1/servers/*` 게임 서버 표면, 복원된 `/v1/data/{table}/*` Data API, 함수, actor, workflow, Jobs, 스케줄, Data 경로의 `413` 거절, 지속형 Jobs 경로(`/v1/projects/{projectId}/jobs`)와 스케줄 경로(`/v1/projects/{projectId}/schedules/{scheduleId}`와 그 `/trigger`)를 포함하므로 TypeScript, Python, Java, Dart에서 생성됩니다(경로 35개, 작업 39개, 스키마 49개). 빌드 수집 스냅샷은 `contracts/yogabase-builds-v1.openapi.json`이며 SHA-256은 `b4b0ad423e71aa35d4334254e0024827a3034f10874db8f785d9ee2aa781a268`입니다. 이는 프로젝트 범위의 `ybt_` 개발자 토큰으로 접근하는 개발자 도구 표면으로, .NET `YogabaseBuildsClient`와 Unity Editor 패키지가 구현하며 다른 언어에서는 의도적으로 생성하지 않습니다. 워크로드 스냅샷은 `contracts/yogabase-delivery-v1.openapi.json`이며 SHA-256은 `d44f95c0364d49071aa29e0d555687c942d91acbc9215cb71bd1eefb294d9c39`입니다. runtime-host 스냅샷은 `contracts/yogabase-runtime-host-v1.openapi.json`이며 SHA-256은 `4954f6c69b9a6e33ca6afd879c8679a1e538d1f549d0dcf8ca85a8b1080fcb29`입니다(설명 두 곳이 바뀌어 2026-11-26에 다시 미러링). 이 문서는 수명 주기 상태와 오류 코드를 위한 서버 측 참조로만 체크인되며 의도적으로 코드 생성을 하지 않습니다. 워크로드는 그 문서가 선언한 instance 주소 경로가 아니라 self-scoped relay 경로를 호출하기 때문입니다. self-scoped runtime-host 스냅샷은 `contracts/yogabase-runtime-host-self-v1.openapi.json`이며 SHA-256은 `2dddade3da72a0167f3dcd92a9a65b0f2065b1cf473f8ad72d56ade61dc67d22`(2026-10-20 미러링, 2026-11-26 다시 미러링)입니다. 이 문서는 워크로드가 호출하는 loopback relay 경로 다섯 개(`POST /runtime-host/v1/self/{heartbeat,ready,reserve,shutdown}`와 `GET /runtime-host/v1/self/assignments`), `headState`와 `headSequence`를 포함한 lease 및 페이지 스키마, 각 경로의 거부 코드, relay 자체의 한도와 본문 없는 `413`, `429`, `504` 응답을 설명합니다(경로 5개, 작업 5개, 스키마 10개). 체크인되어 checksum이 검증되지만 생성하지는 않습니다. 작성된 runtime-host 클라이언트가 그 경로를 직접 호출하며, `YogabaseRuntimeHostContractTests`가 클라이언트의 경로, 한도, 거부 코드를 이 문서에 맞춰 고정합니다. 인접한 checksum, Kiota lock 및 `MANIFEST.json`은 이 저장소를 정확한 계약과 generator에 바인딩합니다. 스냅샷에 `/auth/external/{provider}/start`와 `/return` 경로, 그리고 callback의 `codeVerifier`가 추가되고(2026-10-08) 애플리케이션 트리 네 개를 다시 생성한 뒤, TypeScript(테스트 98개 중 97개 통과, 1개 건너뜀), Python(CPython 3.12와 3.13에서 테스트 111개, 1개 건너뜀), Dart(분석기 이상 없음, 소스 프로그램 5개), Java(main 클래스 검사 5개) 스위트를 2026-10-08에 다시 실행했고 합계는 그대로입니다. 2026-10-20에 고정된 Kiota로 트리 여섯 개를 모두 다시 생성했을 때 커밋된 내용과 달라진 것은 없었습니다. 2026-11-01에 애플리케이션 스냅샷과 빌드 수집 스냅샷을 다시 미러링했습니다. 애플리케이션 문서의 `GameServer`에 선택적 `address`가, 빌드 수집 문서의 `Check`에 선택적 `reportedByClusterAgent`가 추가되었고 경로, 작업, 스키마의 수는 달라지지 않았습니다. Python, Java, Dart 트리는 동결되어 있으므로 TypeScript 트리만 다시 생성했으며, 동결된 트리의 Kiota lock은 이전 애플리케이션 문서의 설명 해시를 그대로 유지하고 `MANIFEST.json`이 현재 해시와 나란히 기록합니다. .NET 클라이언트는 선언하지 않은 멤버를 거부하므로 `YogabaseBuildCheck`에 `ReportedByClusterAgent`를 추가했습니다. 2026-11-26에 두 문서를 다시 미러링했으며 이번에도 경로, 작업, 스키마의 수는 달라지지 않았습니다. 애플리케이션 문서에는 게임 서버 시작의 선택적 `idempotencyKey`(와 `409 server_idempotency_conflict`), 서버 목록의 `X-Yogabase-List-Truncated` 헤더, 모든 `/v1/servers` 경로의 이름 있는 `429`, `504`, `409` 응답, 업로드의 `413 object_too_large`, 두 가지 `403` 코드를 가진 개인 `users/{sub}/` 저장소 접두사, 가입의 `429`, 로그인과 재설정 요청의 `400 credentials_required`, 복구 코드 로그인, 로그아웃 시 토큰 폐기, 스케줄 `deadlineSeconds`의 1시간 상한이 추가되었고, 빌드 수집 문서는 설명 문구만 바뀌었습니다. 이번에도 TypeScript 트리만 다시 생성했습니다. 같은 날 애플리케이션 문서가 네 번 더 바뀌었습니다. 한 번은 `projectOAuth` 스킴의 설명으로, 액세스 토큰이 그 토큰을 발급한 게이트웨이의 환경에 묶인다는 내용이고, 또 한 번은 비밀번호 재설정 완료로, 완료된 재설정이 그 계정이 가진 모든 세션을 끝낸다고 설명하며 이제 `409`(세션을 끝낼 수 없어 아무것도 바뀌지 않았으므로 재설정을 다시 시도)를 선언합니다. 마지막은 `x-yogabase-realtime.authenticationExpiry`로, 세션이 끝난 연결(로그아웃, 관리자의 MFA 재설정, 비활성화 또는 삭제, 완료된 비밀번호 재설정, 인증 앱 등록)은 다음 hub 호출에서, 그렇지 않으면 30초 안에 닫힌다고 설명합니다. 그 뒤 같은 확장이 한 번 더 바뀌어, 그 닫힘은 오류 `invalid_token: The session of this connection has ended.`를 담고 재연결을 허용하지 않는 SignalR close 메시지이며 연결에서 아직 대기 중인 호출도 실패시킨다고 설명합니다(2026-11-27에 다시 미러링). 네 번 모두 수는 달라지지 않았고 TypeScript 트리만 다시 생성했습니다. 두 runtime-host 문서도 같은 날 설명 문구만 바뀌었습니다. self-scoped 문서는 이제 `503 RUNTIME_HOST_UNAVAILABLE`을 `RUNTIME_HOST_INSTANCE_PENDING`과 함께 재시도 가능한 코드로 규정하고(게이트가 열린 빌드는 완료하지 못한 모든 작업의 호출에 이 코드로 답하므로 다시 호출), 이전에는 게이트가 열린 빌드는 이 코드로 답하지 않는다고 했습니다. instance 주소 문서의 `Unavailable` 응답은 로컬 리허설이 빌드를 검증하지 않았기 때문에 컴파일된 게이트가 닫혀 있다고 설명합니다.

`contracts/` 아래의 모든 문서는 마지막 미러링 시점(2026-10-08, self-scoped runtime-host 문서는 2026-10-20과 2026-11-26, instance 주소 runtime-host 문서는 2026-11-26, 애플리케이션 문서와 빌드 수집 문서는 2026-11-01과 2026-11-26에 다시, 애플리케이션 문서는 그날 네 번) 기준으로, 그리고 2026-11-01, 2026-11-25, 2026-11-26에 다시 비교했을 때에도(매번 다섯 문서 모두) 제품이 게시한 같은 이름의 OpenAPI 문서와 바이트 단위로 동일한 사본이며, 위의 digest가 이 저장소가 각 문서의 정확히 어느 판본을 기준으로 빌드되는지를 식별합니다. `ContractDigestTests`는 각 파일을 `.sha256` 사이드카, 그리고 `MANIFEST.json`과 두 README에 게시된 digest에 고정합니다. 이 테스트는 제품을 볼 수 없으므로 그 자체로 바이트 동일성을 증명하지는 않습니다. `MANIFEST.json`은 생성되는 각 계약의 digest를 Kiota가 생성된 트리의 lock에 기록한 설명 해시와 짝지어 두며, 미러링된 애플리케이션 계약에 출하된 어느 언어에도 표면이 없는 작업이 생기면 `ContractOperationParityTests`가 실패합니다. 이전의 `contracts/planned/` 문서는 제품이 빌드와 게임 서버 표면을 구현하는 동안 여기에서 작성된 것이었고, 제품이 두 표면을 모두 게시했으므로 조정하지 않고 삭제되었습니다.

## 로컬 검증

```text
dotnet restore Yogabase.SDKs.slnx --locked-mode
dotnet build Yogabase.SDKs.slnx -c Release --no-restore
dotnet test Yogabase.SDKs.slnx -c Release --no-restore --no-build
dotnet pack src/dotnet/Yogabase.Yogabase.Client/Yogabase.Yogabase.Client.csproj -c Release --no-restore
dotnet pack src/dotnet/Yogabase.Yogabase.RuntimeHost/Yogabase.Yogabase.RuntimeHost.csproj -c Release --no-restore
dotnet pack src/dotnet/Yogabase.Lambda/Yogabase.Lambda.csproj -c Release --no-restore

cd languages/typescript && npm ci && npm test
cd languages/python && python3.13 -m venv .venv && .venv/bin/python -m pip install --require-hashes -r requirements.lock -r build-requirements.lock   # 또는 python3.12. lock은 이 두 버전에서만 해석됩니다
cd languages/python && PYTHONPATH=src .venv/bin/python -X dev -W error::ResourceWarning -m unittest discover -s tests && .venv/bin/python -m build --no-isolation
cd languages/java && mvn -B -q test-compile && mvn -B -q org.apache.maven.plugins:maven-dependency-plugin:3.8.1:build-classpath -Dmdep.outputFile=target/cp.txt
cd languages/java && for c in YogabaseStorageLogicalKeyTest YogabaseGeneratedSurfaceTest YogabaseDeliveryClientTest YogabaseJobsClientTest YogabaseSchedulesClientTest YogabaseSignInTest YogabaseSignInUserAndSignOutTest; do java -cp "target/classes:target/test-classes:$(cat target/cp.txt)" io.yogabase.client.$c || break; done   # the checks are main-method programs; mvn test would run none of them
cd languages/dart && dart pub get --enforce-lockfile && dart analyze --fatal-infos --fatal-warnings && dart run test/yogabase_delivery_source_test.dart && dart run test/yogabase_jobs_source_test.dart && dart run test/yogabase_schedules_source_test.dart && dart run test/yogabase_sign_in_source_test.dart && dart run test/yogabase_sign_in_user_and_sign_out_source_test.dart && dart run test/yogabase_storage_source_test.dart

scripts/compile-unity-editor.sh
```

로그인이 있는 각 클라이언트에는 설치본을 상대로 실행하는 라이브 검사도 있습니다. 이 검사는 `YOGABASE_SMOKE_GATEWAY`, `YOGABASE_SMOKE_PUBLISHABLE_KEY`, `YOGABASE_SMOKE_EMAIL`, `YOGABASE_SMOKE_PASSWORD`(MFA가 없고 이미 확인된 기존 사용자), `YOGABASE_SMOKE_FUNCTION_ID`, `YOGABASE_SMOKE_FUNCTION_VERSION`(`{}`를 받는 배포된 stateless 함수)이 모두 설정되어 있지 않으면 건너뜁니다(Dart는 `SKIPPED`를 출력합니다). Java 클라이언트에는 없습니다. 위의 빌드 단계를 마친 뒤 저장소 루트에서 실행합니다.

```text
dotnet test --project tests/dotnet/Yogabase.Yogabase.Client.Tests -c Release --no-restore --no-build --filter-class Yogabase.Tests.LiveSmokeTests
(cd languages/typescript && npm run build && node --test tests/liveSmoke.test.mjs)
PYTHONPATH=languages/python/src languages/python/.venv/bin/python -m unittest discover -s languages/python/tests -p "test_live*.py"
(cd languages/dart && dart run test/yogabase_live_smoke.dart)
```

Python 줄이 시작 디렉터리를 지정하는 이유는, 저장소 루트에서 `-p "test_live*.py"`만 주고 `unittest discover`를 실행하면 루트를 찾아보고 테스트를 하나도 찾지 못한 채 `NO TESTS RAN`을 보고하기 때문입니다. .NET 검사는 `YOGABASE_SMOKE_TOPIC`(realtime 단계를 추가합니다)과 `YOGABASE_SMOKE_CA_FILE`(게이트웨이의 인증서를 운영 체제가 알지 못할 때 신뢰할 PEM 인증서)도 읽습니다. Node는 그런 인증서를 `NODE_EXTRA_CA_CERTS`로, Python은 `SSL_CERT_FILE`로 받습니다.

[`docs/CLOUD_ENVIRONMENT.md`](docs/CLOUD_ENVIRONMENT.md)는 2026-10-20에 Linux 클라우드 환경에서 이 명령들이 실행된 정확한 도구 체인을 게시자의 digest와 설치 명령과 함께 기록하고, [`docs/PARITY_2026-10-20.md`](docs/PARITY_2026-10-20.md)는 그날 모든 클라이언트를 제품과 비교한 결과와 각 테스트 모음의 결과를 기록합니다.

`scripts/compile-unity-editor.sh`는 Unity 패키지의 Editor 스크립트(Runtime 폴더는 제외)를 실제
Unity Editor 컴파일 환경에서 컴파일 검사합니다. Unity 자체의 Bee 빌드가 Editor 어셈블리용으로
이미 작성한 response 파일을 재사용하여 Editor 설치본 참조, define, 언어 버전을 유지하고 이
패키지의 소스로 바꿔 넣습니다. `UNITY_RSP`로 해당 파일을 지정하세요. 지정하지 않으면 스크립트는
기본 로컬 Unity 프로젝트 폴더 한 곳을 찾아봅니다. response 파일이나 .NET SDK 아래의 Roslyn
컴파일러를 찾지 못하면, 수행하지 않은 통과를 보고하는 대신 스크립트를 검사하지 않았다고 알리고
종료 코드 2로 끝납니다.

`scripts/regenerate-clients.sh`를 실행하면 다섯 계약을 모두 검증하고, 고정된 Kiota 1.34.1을 복원하고, 네 개의 애플리케이션 클라이언트를 모두 다시 생성하며, Java와 Dart의 Delivery 프로토콜 클라이언트를 다시 생성합니다. 두 runtime-host 계약과 builds 계약은 checksum만 검증하며 생성하지 않고, 작성된 runtime-host, builds, Lambda 모듈은 재생성 대상 소스가 아닙니다. 작성된 Delivery facade는 보존됩니다. 각 생성 언어 폴더는 자체 package manifest, 사용 가능한 경우 dependency lock, Kiota lock, 소스, 문서 및 conformance helper를 유지합니다. 다운로드한 도구, 캐시, 의존성 트리와 빌드 중간 산출물은 제외됩니다.

### 자체 호스팅 설치에 클라이언트 연결하기

.NET 클라이언트의 공개 진입점은 `Yogabase.Yogabase.YogabaseClient`입니다. 공개 생성자가 없으며, 호출 측은 정적 `YogabaseClient.CreateAsync(Uri gatewayEndpoint, string publishableKey, YogabaseClientOptions? options = null, CancellationToken cancellationToken = default)` 팩토리 메서드를 통해 이를 생성합니다. `gatewayEndpoint`는 설치본의 애플리케이션 게이트웨이 origin으로, 설치본의 클라이언트 구성이 지정한 origin과 정확히 같아야 합니다. `CreateAsync`는 다른 origin을 `client_config_origin_mismatch`로 거부하기 때문입니다. Console의 Get started 페이지 3단계(Connect a client)가 이 origin을 보여 주고 **Copy gateway origin**을 제공합니다. `publishableKey`는 환경의 Designer에서 애플리케이션 Authentication을 처음 켤 때 Console이 보여 준 publishable key입니다. 일반 `http://`는 `AllowInsecureLoopback`을 사용하는 loopback origin에만 허용됩니다.

```csharp
using Yogabase.Yogabase;

await using var yogabase = await YogabaseClient.CreateAsync(
    new Uri("https://<installation-host>"),
    "<publishable-key>");

await yogabase.Auth.SignInWithPasswordAsync("<user-email>", "<user-password>");
```

`<installation-host>`와 `<publishable-key>`는 플레이스홀더이며, 이 저장소는 둘 중 어느 것도 정하지 않습니다. 게이트웨이 origin은 Console의 Get started 페이지가 보여 주고 복사해 주는 공개된 사실입니다. 환경마다 publishable key는 하나입니다. 이 키는 환경의 Designer에서 애플리케이션 Authentication을 켤 때, 또는 키가 없는 환경에 처음 배포할 때 만들어지고 그때 정확히 한 번만 표시되며, 그 뒤에는 Console이 SHA-256 체크섬만 보여 주고 키를 다시 보여 줄 수 없으므로 그 순간에 키를 클라이언트 자체의 구성에 보관하세요. 빌드를 배포해도 키는 그대로 유지되고, bootstrap 문서가 알려 주는 클라이언트 id, scope, redirect URI, realtime endpoint도 유지되므로 이 키와 함께 출하한 클라이언트는 배포가 바뀌어도 고칠 필요가 없습니다(2026-11-17부터이며, 그 전에는 릴리스가 키를 교체했습니다). Authentication을 껐다가 다시 켜면 키가 교체되며, 알 수 없는 키나 끝내 적용되지 않은 배포에서 나온 키는 `404 client_config_not_found`로 답합니다. 실제 publishable key는 `sy_pub_`로 시작하며, 그렇지 않은 값은 `CreateAsync`가 거부합니다.

`SignInWithPasswordAsync`는 브라우저 없이 사용자를 로그인시키고 다른 모든 호출이 쓰는 토큰을 보관합니다. 반환되는 세션은 사용자를 알려 줍니다. `Subject`는 사용자의 id이며, 게이트웨이가 access token과 함께 돌려주는 identity token에서 읽습니다. access token은 게이트웨이가 자신만 읽을 수 있게 암호화합니다(이 수정 전에는 실제 게이트웨이에서 `Subject`가 `null`이었습니다). `Auth.LogoutAsync()`는 게이트웨이에서 로그아웃합니다. 세션의 access token을 bearer로 보내 게이트웨이가 그 refresh token을 폐기하게 하고(access token이 곧 만료되면 대신 realm의 폐기 endpoint에서 refresh token을 폐기합니다), 그 뒤에야 저장된 세션을 지웁니다. 인증 앱을 잃은 사용자는 `Auth.SignInWithRecoveryCodeAsync`로 로그인합니다. 세션의 토큰은 그것을 발급한 환경의 게이트웨이만 받아들입니다. 사용자는 이미 존재해야 합니다. 사용자는 이메일 주소와 비밀번호로 가입하고(프로젝트의 게이트웨이는 열린 가입으로 실행됩니다), 자체 호스팅 설치가 확인을 끄지 않았다면 로그인하기 전에 주소를 확인해야 하며, 이때 이메일 전송 수단이 없으면 가입은 `503 authentication_email_unavailable`로 답합니다. 확인 링크는 30분 동안 유효하며 가입할 때만 발송됩니다. 링크가 만료된 사용자는 대신 비밀번호 재설정을 완료하여 주소를 확인합니다(`Auth.RequestPasswordResetAsync`를 호출한 뒤, 재설정 링크의 토큰으로 `Auth.CompletePasswordResetAsync`를 호출합니다. 이 링크도 30분 동안 유효하고 같은 메일함으로 갑니다). 다시 가입하면 `409 account_exists`로 답합니다. 확인을 꺼 둔 설치에서는 `Auth.SignUpAsync(email, password)`가 즉시 동작하여 새 사용자가 바로 로그인할 수 있으며, 이미 계정이 있는 주소로 가입하면 `account_exists`(`409`)로 실패하고 그 뒤 `SignInWithPasswordAsync`는 성공합니다. 거절 목록은 [클라이언트 README](src/dotnet/Yogabase.Yogabase.Client/README.md#getting-started)에 있습니다. 아직 NuGet에 올라간 패키지가 없으므로 이 저장소의 체크아웃에서 클라이언트 프로젝트를 참조하세요. TypeScript 클라이언트도 `YogabaseSession.signInWithPassword`로 같은 방식으로 로그인하며(제공자를 통할 때는 `startExternalSignIn`과 `completeExternalSignIn`) Node에서만 동작합니다. [README](languages/typescript/README.md#getting-started)를 참고하세요.

로그인한 뒤에는 같은 클라이언트로 배포된 함수를 id와 버전으로 호출하고, 지속형 job을 제출하고, 호스팅 서버를 시작합니다. Console의 Hello world 템플릿을 동기 호출하자 약 1초 만에 결과 `Completed`와 텍스트 `Hello, <payload>!`가 돌아왔습니다. job은 Console의 Durable jobs 패널에서도 제출할 수 있지만, 여기서는 클라이언트가 제출하고 상태를 폴링하고 결과를 읽습니다.

```csharp
using System.Text;

var invocation = await yogabase.Functions.InvokeAsync("hello-world", "1", new YogabaseInvocationRequest
{
    IdempotencyKey = Guid.NewGuid().ToString("N"),
    CorrelationId = "first-call",
    Deadline = DateTimeOffset.UtcNow.AddSeconds(20),
    Mode = YogabaseInvocationMode.Synchronous,
    InlinePayload = Encoding.UTF8.GetBytes("world"),
});
Console.WriteLine($"{invocation.Outcome}: {Encoding.UTF8.GetString(invocation.InlineResult ?? [])}");

var job = await yogabase.Jobs.SubmitAsync(new YogabaseJobSubmitRequest
{
    JobType = "hello-world",                  // 배포된 함수의 id
    IdempotencyKey = "first-job-1",           // 이 제출을 재시도하는 동안 같은 값을 유지
    Payload = Encoding.UTF8.GetBytes("world"),
    MaxAttempts = 3,
});
while (!job.IsTerminal)
{
    await Task.Delay(TimeSpan.FromSeconds(1));
    job = await yogabase.Jobs.GetAsync(job.JobId);
}
if (job.Status == YogabaseJobStatus.Succeeded && job.ResultReference is not null)
{
    var result = await yogabase.Jobs.GetResultAsync(job.JobId);   // result.Content, result.Digest
}

var server = await yogabase.Servers.StartAsync("<service-id>");   // Console에서 업로드한 호스팅 서비스
server = await yogabase.Servers.GetAsync(server.ServerId);
Console.WriteLine(server.FindPort("game")?.Endpoint);             // host:port, 빌드가 그 포트를 선언하지 않으면 null
```

TypeScript 클라이언트는 `YogabaseSession`, 생성된 `yogabase.v1.projects…invoke.post`와 `yogabase.v1.servers.start.post` 빌더, 작성된 `YogabaseJobsClient`로 같은 호출에 이르며([README](languages/typescript/README.md#getting-started) 참고), Unity 빌드는 .NET 클라이언트를 그대로 담고 있습니다. 함수 로그는 Console에서 볼 수 없습니다.

Python 클라이언트도 같은 방식으로 로그인합니다. `session = await sign_in_with_password("https://<installation-host>", "<publishable-key>", "<user-email>", "<user-password>")`는 Kiota 인증 공급자이자 Jobs·schedules 클라이언트의 토큰 원천인 세션을 반환하며, 거절은 같은 코드의 `YogabaseAuthError`입니다. 제공자를 통할 때는 `start_external_sign_in`과 `complete_external_sign_in`입니다. [Getting started](languages/python/README.md#getting-started)를 참고하세요. 아직 PyPI에 올라가 있지 않으며, 실제로 실행해 본 Python 3.12와 3.13만 지원합니다.

Dart 클라이언트도 같은 방식으로 로그인하며 Dart VM에서만 동작합니다. `final session = await signInWithPassword(Uri.parse('https://<installation-host>'), '<publishable-key>', '<user-email>', '<user-password>')`는 Kiota 인증 공급자인 세션(`DefaultRequestAdapter(authProvider: session)`)을 반환하며, 거절은 같은 코드의 `YogabaseAuthException`입니다. 제공자를 통할 때는 `startExternalSignIn`과 `completeExternalSignIn`입니다. [Getting started](languages/dart/README.md#getting-started)를 참고하세요. 아직 pub.dev에 올라가 있지 않으며, 실제로 실행해 본 Dart 3.13.5에서만 확인했습니다.

Java 클라이언트도 같은 방식으로 로그인합니다. `YogabaseSession session = YogabaseSignIn.signInWithPassword(URI.create("https://<installation-host>"), "<publishable-key>", "<user-email>", "<user-password>")`는 Kiota `AccessTokenProvider`인 세션을 반환하며(`YogabaseApplicationClient.forSession(session)`이 그 위에 애플리케이션 클라이언트를 만들고, `session.projectId()`는 Jobs와 스케줄 클라이언트가 받는 값입니다), 거절은 같은 코드의 `YogabaseAuthException`입니다. 제공자를 통할 때는 `startExternalSignIn`과 `completeExternalSignIn`입니다. [Signing in](languages/java/README.md#signing-in)을 참고하세요. 아직 Maven Central에 올라가 있지 않으며, loopback 포트의 가짜 게이트웨이를 상대로만 실행했습니다.

Google, Microsoft, Apple로 로그인하는 일은 .NET, TypeScript, Python, Java, Dart 클라이언트 모두 애플리케이션 자체의 브라우저 단계를 둘러싼 두 번의 호출입니다. 각 제공자에 등록할 주소는 `https://<gateway>/auth/external/<provider id>/return`입니다. 게이트웨이 경로 코드를 바탕으로 쓴 fake transport 테스트로만 실행했고 실제 제공자를 상대로는 실행된 적 없으며, 거절 목록은 각 클라이언트 README의 "Signing in with a provider"에 있습니다.

개발자 토큰은 다른 자격 증명입니다. 프로젝트의 Settings 페이지에서 발급되며 한 번만 표시되고 폐기할 수 있고, 도구(예: 빌드 업로드)를 위한 것이지 애플리케이션을 위한 것이 아닙니다. 애플리케이션이 지니는 것은 publishable key와 사용자 자신의 access token뿐입니다.

publishable key는 Secret이 아닙니다. 이는 게이트웨이에 프로젝트를 식별시키는 값이며 클라이언트 코드에 포함해도 안전하고, 그 자체로는 아무것도 인증하지 않습니다. 이 키로 가져오는 bootstrap 문서에는 endpoint, 식별자, 기능 사실만 담깁니다. Yogabase는 클라이언트가 대신 보유할 수 있는 권한 있는 대응 키를 발급하지 않습니다. 인증이 필요한 모든 호출은 프로젝트의 OIDC authority에서 받은 사용자별 access token을 사용하므로, 클라이언트는 프로젝트 전체를 대변하는 자격 증명을 결코 포함하지 않습니다.

명명된 Console 시트를 사용하는 설치본에서는 설치본의 Console인 `https://<console-host>/console-seat/claim`에서 시트를 확보합니다. Console 호스트는 설치본의 소유자가 제공하며 일반적으로 위의 애플리케이션 게이트웨이 호스트와 다르고, Console 시트는 SDK 호출을 인증하지 않습니다.

## 플랫폼 적격성

생성된 REST 소스만으로 production 플랫폼 통합이 적격해지는 것은 아닙니다. `netstandard2.1` 호환성만으로 Unity 또는 AOT가 적격하다는 뜻도 아닙니다. Python 패키지는 2026-10-08(macOS arm64)과 2026-10-20(Linux x86-64)에 소스에서, 2026-10-07에 빌드한 wheel에서(외부 로그인을 추가하기 전) 테스트를 통과했고, Dart 패키지는 2026-10-08(macOS arm64)과 2026-10-20(Linux x86-64)에 분석과 독립 실행 소스 검사를 통과했습니다. .NET, TypeScript, Python, Dart의 live smoke 테스트(비밀번호 로그인, 함수 하나, Storage)는 2026-10-10에 로컬 설치를 상대로, 2026-10-12에 공개 게이트웨이 이름을 통해 통과했으며, 2026-10-27에는 .NET 클라이언트로 작성한 테스트 프로그램이 이메일 확인을 끈 실제 설치를 상대로 처음 사용하는 경로를 실행했습니다. 가입, 로그인, 배포된 Hello world 함수의 동기 호출(결과 `Completed`), 그리고 지속형 job(`Succeeded`, 결과까지 읽음)입니다. 그 설치본에서는 빌드 검사가 켜져 있지 않아 서버 시작이 실행되지 않았습니다. 2026-10-31에는 `Servers.StartAsync`로 설치본에서 서버를 시작했고, 서버 주소가 돌아왔으며, 그 주소로 보낸 UDP 데이터그램을 서버가 되돌려 보냈습니다. 그 밖에는 어떤 것도 설치본을 상대로 실행된 적이 없습니다. Android, Flutter, Kotlin/JVM 런타임 통합, 애플리케이션 클라이언트의 Unity IL2CPP, 네이티브 보안 저장소, interactive cookie 처리, .NET 이외의 SignalR 통합, 실제 외부 제공자를 통한 로그인 및 live-gateway conformance는 지원을 주장하기 전에 각각 명시적인 플랫폼 증거가 필요합니다.

runtime-host 모듈과 Unity 패키지는 체크인된 계약을 기준으로 작성되었고, 이 저장소에서는 fake transport 단위 테스트로 검증되며 이 테스트는 클라이언트의 경로, 한도, 거부 코드를 self-scoped relay 문서에 맞춰 고정하기도 합니다. Unity 패키지의 0.1.0 runtime 모듈은 실제로 실행되었습니다. Unity 6000.5.7f1로 IL2CPP Linux arm64 전용 서버에 컴파일되어 자체 호스팅 Yogabase 설치본에서 호스팅되었고, heartbeat와 Ready 호출이 Pod 로컬 relay를 통해 수락되었습니다. 처음은 인스턴스가 Ready에 도달한 2026-09-07이었고, 2026-09-16과 2026-09-17에도 다시 수락되었습니다. 같은 실행에서 query string `resumeToken`을 담은 assignment polling이 첫 페이지 이후로 넘어가지 못한다는 사실도 드러났습니다. 제품의 relay가 query string을 버렸기 때문입니다. 2026-09-17에 이루어진 제품 수정은 아직 실제 환경에서 관찰되지 않았으며, 아직 relay를 통해 빌드에 allocation이 전달된 적은 없습니다. 현재 버전인 .NET 패키지 0.2.0과 Unity 패키지 0.3.0은 시작 대기 동작, 페이지 head, relay의 본문 없는 응답에 대한 예외를 포함해 IL2CPP 빌드나 실제 relay에서 실행된 적이 없으며, 계열별 runtime-host conformance 배터리(restart, replay, duplicate, stale-epoch, double-allocation, reservation-expiry, disconnect, Pod 교체, drain/shutdown 경합, credential-confusion, secret-negative)도 실행하지 않았습니다. 두 가지 모두 적격성이 검증되지 않은 preview로 취급하세요.

## 라이선스

이 저장소는 Apache License, Version 2.0으로 배포되며 전문은 [`LICENSE.md`](LICENSE.md)에 있습니다. Copyright 2026 Yogabase.

서드파티 고지는 [`NOTICE`](NOTICE)에 있습니다. runtime-host 클라이언트는 Agones C# 및 Unity 클라이언트 SDK를 변형한 파생물이고, `Yogabase.Lambda`는 Nakama Plus의 runtime-module 형태를 따르며, 둘 다 Apache-2.0입니다. 변경하지 않은 라이선스 원문은 [`licenses/`](licenses/) 아래에 있고 복사 경계는 [`docs/REFERENCE_REVIEW.md`](docs/REFERENCE_REVIEW.md)에 기록되어 있습니다. 모든 패키지 의존성과 그 라이선스 및 의무는 [`docs/DEPENDENCY_LICENSES.md`](docs/DEPENDENCY_LICENSES.md)에 정리되어 있습니다.
