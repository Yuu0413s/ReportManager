import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import {
	ApiResponseError,
	deleteReport,
	downloadReportFile,
	fetchFacilities,
	fetchReports,
	fileNotFoundErrorCode,
	type ReportResponse,
	type ReportSortOrder,
	type ReportUpdateRequest,
	type SaveOptions,
	updateReport,
} from "./api/reports.ts";
import { ReportFilters } from "./components/ReportFilters.tsx";
import { ReportTable } from "./components/ReportTable.tsx";
import { ReportUploadPanel } from "./components/ReportUploadPanel.tsx";

type ReportsState =
	| { status: "loading" }
	| { status: "failed" }
	// isStale は、取り直しに失敗して前の一覧を出したままにしているか
	| { status: "loaded"; reports: ReportResponse[]; isStale: boolean };

const loadingState: ReportsState = { status: "loading" };

// もう1人の変更を自分の画面に出すまでの間隔
const autoReloadIntervalMilliseconds = 30_000;

// 応答の Content-Disposition からファイル名が取れなかったときの名前
const fallbackReportFileName = "作業報告書.docx";

const objectUrlRevokeDelayMilliseconds = 40_000;

export default function App() {
	const [facility, setFacility] = useState<string | null>(null);
	const [sort, setSort] = useState<ReportSortOrder>("newest");
	const [reportsState, setReportsState] = useState<ReportsState>(loadingState);
	// null は、まだ一度も読み終えていない状態
	const [facilities, setFacilities] = useState<string[] | null>(null);
	const [isFacilitiesFailed, setIsFacilitiesFailed] = useState(false);
	// 報告書を上げた・置き換えたとき（ReportUploadPanel）、消したとき・開こうとしたら行が無かったとき（reloadWithoutReport）、
	// 保存が終わっても一覧の読み直しが届いていないとき（saveReportChanges）、前の読み込みを始めてから autoReloadIntervalMilliseconds たったとき（一覧を読む effect）に
	// 1 増やし、一覧と施設名の一覧を読み直させる
	const [reloadKey, setReloadKey] = useState(0);
	// 保存・削除が終わるまで、その行の入力を押せなくする。続けて2つ変えたとき、前の保存の失敗で元に戻すと、あとの変更まで消えるため。
	// 削除の送信中は、消している行への保存（PATCH）が 404 になるため（deleteReportAndReload）
	const [savingReportIds, setSavingReportIds] = useState<ReadonlySet<number>>(
		new Set(),
	);
	// 一覧を読む effect は savingReportIds を依存に入れず（保存のたびに読み直さないため）、ここから今の値を読む
	const savingReportIdsRef = useRef<ReadonlySet<number>>(savingReportIds);
	// ファイルを取っている間、その行の「開く」を押せなくする。続けて押すと同じファイルを何本も並べて取り、
	// 大きなファイル（上限はサーバーの Upload:MaxRequestBytes）だとその本数分のメモリを使うため（取ったファイルは 40 秒残す。objectUrlRevokeDelayMilliseconds）
	const [openingReportIds, setOpeningReportIds] = useState<ReadonlySet<number>>(
		new Set(),
	);
	// 画面が描き直される前に続けて押されても、ここで見分ける（openReportFile）
	const openingReportIdsRef = useRef<ReadonlySet<number>>(openingReportIds);
	// 保存・開く・削除の失敗を出す。出す場所を1つにして、利用者がどこを見ればよいか迷わないようにする
	const [operationErrorMessage, setOperationErrorMessage] = useState<
		string | null
	>(null);
	// 一覧の読み直しの応答がまだ届いていないか。保存が終わった時点で届いていなければ、読み直しをやり直す（saveReportChanges）。
	// 次の自動の読み直しの時間になっても応答が無いことを見分けるのにも使う（一覧を読む effect）
	const isReportsLoadingRef = useRef(false);
	// 今の一覧の読み直しを止める道具。保存・削除のあと、effect の後片付けを待たずにその場で止めるために持っておく（saveReportChanges・reloadWithoutReport）
	const reportsAbortControllerRef = useRef<AbortController | null>(null);
	// 備考のポップアップを開いている間と、金額欄にカーソルがある間（ReportTable が知らせる）
	const [isEditing, setIsEditing] = useState(false);
	const isPageVisible = useSyncExternalStore(
		subscribeToPageVisibility,
		isDocumentVisible,
	);
	const isReloadPaused = isEditing || !isPageVisible;

	// 一覧と同じきっかけ（reloadKey と isReloadPaused）で読み直す。もう1人が上げた・消した施設もプルダウンに出すため。
	// 施設や並び順を変えても施設名の一覧は変わらないので、そのときは読み直さない
	// biome-ignore lint/correctness/useExhaustiveDependencies: reloadKey は中で使わないが、変わったときに読み直すために入れている
	useEffect(() => {
		if (isReloadPaused) {
			return;
		}
		const controller = new AbortController();
		fetchFacilities(controller.signal)
			.then((facilityNames) => {
				setFacilities(facilityNames);
				// 一度失敗したあとで読み直しに成功したときに、失敗の表示を消すため
				setIsFacilitiesFailed(false);
			})
			.catch(() => {
				if (!controller.signal.aborted) {
					setIsFacilitiesFailed(true);
				}
			});
		return () => controller.abort();
	}, [reloadKey, isReloadPaused]);

	// 後片付けで止めるのは、プルダウンを続けて変えたとき、前の条件の応答があとから届いて
	// 一覧を上書きし、プルダウンと一覧が食い違うのを防ぐため。
	// reloadKey で読み直すときは、条件が同じなので前の一覧を出したままにする（読み込み中…に戻すと表が消えて位置がずれる）。
	// 書いている間と画面が見えていない間は、読まずに終わる。自動の読み直しのタイマーだけを止めないのは、途中だった読み込みや
	// アップロードなどによる読み直しが届いたとき、もう1人が金額を変えていると金額欄が作り直され（ReportTable の key）、
	// 行を消していると金額欄や備考のポップアップごと消えて、書きかけの内容が失われるため。
	// 入力中の金額欄だけを守る案は、もう1人が指示を変えるか行を消すと金額欄ごと消えるので採らなかった。
	// 止める理由が無くなると effect が動き直し、すぐに読み直す
	// biome-ignore lint/correctness/useExhaustiveDependencies: reloadKey は中で使わないが、変わったときに読み直すために入れている
	useEffect(() => {
		if (isReloadPaused) {
			// 止めた読み込みの次が始まらないので、ここで戻さないと「途中」のままに見える
			isReportsLoadingRef.current = false;
			return;
		}
		const controller = new AbortController();
		reportsAbortControllerRef.current = controller;
		isReportsLoadingRef.current = true;
		fetchReports({ facility, sort, signal: controller.signal })
			.then((reports) => {
				// 読み終えたあとに abort() しても Promise は失敗にならないので、止めた読み込みの一覧はここで捨てる。
				// 読み込み中の印は、止めた側（次の読み込みか、上の isReloadPaused の分岐）が付け直すので触らない
				if (controller.signal.aborted) {
					return;
				}
				isReportsLoadingRef.current = false;
				setReportsState((current) => ({
					status: "loaded",
					reports: keepReportsBeingSaved(
						reports,
						current,
						savingReportIdsRef.current,
					),
					isStale: false,
				}));
			})
			.catch(() => {
				// abort() で止めた読み込み（条件を変えた・読み直しをやり直した・書き始めた・画面が見えなくなった）は失敗にしない。
				// 読み込み中の印に触らないのは、上の then と同じ理由
				if (!controller.signal.aborted) {
					isReportsLoadingRef.current = false;
					setReportsState(toLoadFailedState);
				}
			});
		// setInterval にしないのは、条件を変えたり保存したりして読み直したときも、そこから間隔を数え直すため
		const reloadTimeoutId = setTimeout(() => {
			// この時間になっても応答が無ければ失敗として知らせる。次の読み直しが abort() で止めるので、catch では失敗にならないため
			if (isReportsLoadingRef.current) {
				setReportsState(toLoadFailedState);
			}
			setReloadKey((currentKey) => currentKey + 1);
		}, autoReloadIntervalMilliseconds);
		return () => {
			clearTimeout(reloadTimeoutId);
			controller.abort();
		};
	}, [facility, sort, reloadKey, isReloadPaused]);

	// 施設名の一覧を読み直したとき、選んでいる施設が無くなっていたら（その施設の最後の報告書を消したなど）絞り込みを「すべて」に戻す。
	// 戻さないと、プルダウンは選べる値に無いので「すべて」に見えるのに、一覧はその施設で絞ったまま 0 件になる。
	// 削除の処理の中で「最後の1件だったか」を数えないのは、一覧が全件を持っているとは限らず、もう1人の削除にも効かないため。
	// 一度も読み終えていない（null）ときは、無くなったかを判断できないので戻さない。
	// 施設名の一覧の読み込みに失敗したときは facilities が前のまま変わらないので、戻さない
	// biome-ignore lint/correctness/useExhaustiveDependencies: selectFacility は描画のたびに作り直すが、中身は state の setter だけで変わらない
	useEffect(() => {
		if (
			facility !== null &&
			facilities !== null &&
			!facilities.includes(facility)
		) {
			selectFacility(null);
		}
	}, [facilities, facility]);

	// 条件を変えたら、新しい一覧が届くまで前の条件の一覧を出さない。
	// 読み込み中に戻すのを上の useEffect の中にまとめないのは、effect が描画のあとに動くため、
	// 新しい条件のプルダウンと前の条件の表が一瞬並んで見えてしまうから
	function selectFacility(selectedFacility: string | null) {
		setFacility(selectedFacility);
		setReportsState(loadingState);
	}

	function selectSort(selectedSort: ReportSortOrder) {
		setSort(selectedSort);
		setReportsState(loadingState);
	}

	function reloadReportsAndFacilities() {
		setReloadKey((currentKey) => currentKey + 1);
	}

	function markSaving(reportId: number, isSaving: boolean) {
		const nextIds = toReportIdsWith(
			savingReportIdsRef.current,
			reportId,
			isSaving,
		);
		savingReportIdsRef.current = nextIds;
		setSavingReportIds(nextIds);
	}

	function markOpening(reportId: number, isOpening: boolean) {
		const nextIds = toReportIdsWith(
			openingReportIdsRef.current,
			reportId,
			isOpening,
		);
		openingReportIdsRef.current = nextIds;
		setOpeningReportIds(nextIds);
	}

	// ID で探して置き換える。保存の途中に絞り込みを変えると、一覧は「読み込み中」や別の条件の一覧に変わっているので、
	// そこへ前の一覧の行を差し込まない（条件に合わない行が出るため）
	function replaceReport(replacement: ReportResponse) {
		setReportsState((current) => {
			if (
				current.status !== "loaded" ||
				!current.reports.some((report) => report.id === replacement.id)
			) {
				return current;
			}
			return {
				...current,
				reports: current.reports.map((report) =>
					report.id === replacement.id ? replacement : report,
				),
			};
		});
	}

	// 一覧が loaded で、その ID の行があるときだけ外す（replaceReport と同じ理由）
	function removeReport(reportId: number) {
		setReportsState((current) => {
			if (
				current.status !== "loaded" ||
				!current.reports.some((report) => report.id === reportId)
			) {
				return current;
			}
			return {
				...current,
				reports: current.reports.filter((report) => report.id !== reportId),
			};
		});
	}

	// 消した（または、もう1人が消していた）行を外し、一覧と施設名の一覧を読み直す。
	// 前の読み直しはその場で止める。消す前に始まった読み直しが消したあとに届くと、消した行が一覧に戻るため（saveReportChanges と同じ理由）。
	// 保存と違って、読み直しが途中かどうかにかかわらず必ず読み直す。その施設が無くなっていれば施設名の一覧から外すため
	function reloadWithoutReport(reportId: number) {
		removeReport(reportId);
		reportsAbortControllerRef.current?.abort();
		reloadReportsAndFacilities();
	}

	async function openReportFile(report: ReportResponse, reportLabel: string) {
		if (openingReportIdsRef.current.has(report.id)) {
			return;
		}
		setOperationErrorMessage(null);
		markOpening(report.id, true);
		try {
			const { blob, fileName } = await downloadReportFile(report.id);
			saveBlobAsFile(blob, fileName ?? fallbackReportFileName);
		} catch (error) {
			// 404 で FileNotFound でなければ、行がもう無い（もう1人が消していた）ので、削除と同じく一覧から外して読み直す
			if (
				error instanceof ApiResponseError &&
				error.status === 404 &&
				error.errorCode !== fileNotFoundErrorCode
			) {
				reloadWithoutReport(report.id);
			}
			setOperationErrorMessage(toOpenErrorMessage(error, reportLabel));
		} finally {
			markOpening(report.id, false);
		}
	}

	// 送っている間はその行を保存中にして、入力・「開く」・「削除」を押せなくする。消している行への PATCH が 404 になるため
	async function deleteReportAndReload(report: ReportResponse) {
		setOperationErrorMessage(null);
		markSaving(report.id, true);
		try {
			await deleteReport(report.id);
			reloadWithoutReport(report.id);
		} catch (error) {
			// 404 はもう1人が先に消していたとき。利用者が望んだ「消えた状態」にはなっているので、成功と同じく一覧から外す
			if (error instanceof ApiResponseError && error.status === 404) {
				reloadWithoutReport(report.id);
			}
			setOperationErrorMessage(toDeleteErrorMessage(error));
		} finally {
			markSaving(report.id, false);
		}
	}

	// 失敗したら、もう一度一覧を取り直さずに、保存を始める前の行に戻す。
	// 取り直すと、もう1人の変更まで混ざり、どれが元に戻ったのか分かりにくいため
	async function saveReportChanges(
		report: ReportResponse,
		changes: ReportUpdateRequest,
		options: SaveOptions,
	): Promise<boolean> {
		setOperationErrorMessage(null);
		markSaving(report.id, true);
		if (options.isOptimistic) {
			replaceReport({ ...report, ...changes });
		}
		try {
			replaceReport(await updateReport(report.id, changes));
			// まだ届いていない読み直しは、この保存の前に DB を読んだかもしれない。そのまま届くと、保存した行が古い値に戻るので、
			// 読み直しをやり直す（施設名の一覧もいっしょに取り直す）。
			// 前の読み直しはその場で止める。effect の後片付けを待つと、下の finally で保存中の印が外れてから止まるまでの間に
			// 前の応答が届き、保存した行が一瞬古い値に戻るため。
			// 保存と読み直しに番号を振って新しいほうを残す案は、番号の出し入れが増えて読みにくいので採らなかった
			if (isReportsLoadingRef.current) {
				reportsAbortControllerRef.current?.abort();
				reloadReportsAndFacilities();
			}
			return true;
		} catch (error) {
			replaceReport(report);
			setOperationErrorMessage(toSaveErrorMessage(error));
			return false;
		} finally {
			markSaving(report.id, false);
		}
	}

	function showInvalidAmountError() {
		setOperationErrorMessage("金額は0以上の整数で入れてください");
	}

	const isFacilitiesUnavailable = facilities === null && isFacilitiesFailed;
	const isListStale =
		reportsState.status === "loaded" &&
		!isFacilitiesUnavailable &&
		(reportsState.isStale || isFacilitiesFailed);

	return (
		<main className="report-page">
			<h1 className="report-page__heading">作業報告書の管理</h1>
			<ReportUploadPanel onReportsChanged={reloadReportsAndFacilities} />
			<ReportFilters
				facilities={facilities ?? []}
				facility={facility}
				sort={sort}
				isListStale={isListStale}
				onFacilityChanged={selectFacility}
				onSortChanged={selectSort}
			/>
			{operationErrorMessage !== null && (
				<p className="report-operation-error" role="alert">
					{operationErrorMessage}
				</p>
			)}
			<ReportsContent
				reportsState={reportsState}
				isFacilitiesUnavailable={isFacilitiesUnavailable}
				savingReportIds={savingReportIds}
				openingReportIds={openingReportIds}
				onReportChangesRequested={saveReportChanges}
				onInvalidAmountEntered={showInvalidAmountError}
				onReportFileOpenRequested={openReportFile}
				onReportDeleteRequested={deleteReportAndReload}
				onEditingChanged={setIsEditing}
			/>
		</main>
	);
}

function ReportsContent({
	reportsState,
	isFacilitiesUnavailable,
	savingReportIds,
	openingReportIds,
	onReportChangesRequested,
	onInvalidAmountEntered,
	onReportFileOpenRequested,
	onReportDeleteRequested,
	onEditingChanged,
}: {
	reportsState: ReportsState;
	isFacilitiesUnavailable: boolean;
	savingReportIds: ReadonlySet<number>;
	openingReportIds: ReadonlySet<number>;
	onReportChangesRequested: (
		report: ReportResponse,
		changes: ReportUpdateRequest,
		options: SaveOptions,
	) => Promise<boolean>;
	onInvalidAmountEntered: () => void;
	onReportFileOpenRequested: (
		report: ReportResponse,
		reportLabel: string,
	) => void;
	onReportDeleteRequested: (report: ReportResponse) => void;
	onEditingChanged: (isEditing: boolean) => void;
}) {
	// 施設名の一覧を一度も読めていないときの失敗も、一覧の失敗と同じ場所・同じ文言で出す。
	// 出さないと、プルダウンが「すべて」だけになり、絞り込めない理由が分からない。
	// 一度でも読めていれば、前の施設名で絞り込めるので表を消さず、取り直しの失敗として知らせる（isListStale）
	if (isFacilitiesUnavailable || reportsState.status === "failed") {
		return <p className="report-message">一覧を読み込めませんでした</p>;
	}
	if (reportsState.status === "loading") {
		return <p className="report-message">読み込み中…</p>;
	}
	if (reportsState.reports.length === 0) {
		return <p className="report-message">該当する報告書はありません</p>;
	}
	return (
		<ReportTable
			reports={reportsState.reports}
			savingReportIds={savingReportIds}
			openingReportIds={openingReportIds}
			onReportChangesRequested={onReportChangesRequested}
			onInvalidAmountEntered={onInvalidAmountEntered}
			onReportFileOpenRequested={onReportFileOpenRequested}
			onReportDeleteRequested={onReportDeleteRequested}
			onEditingChanged={onEditingChanged}
		/>
	);
}

// 出している一覧があれば残し、古いことだけを知らせる。まだ一覧が無ければ、失敗の文を出す。
// 一覧を残しても条件と食い違わないのは、条件を変えると読み込み中に戻る（selectFacility・selectSort）ため
function toLoadFailedState(current: ReportsState): ReportsState {
	return current.status === "loaded"
		? { ...current, isStale: true }
		: { status: "failed" };
}

function subscribeToPageVisibility(onVisibilityChanged: () => void) {
	document.addEventListener("visibilitychange", onVisibilityChanged);
	return () =>
		document.removeEventListener("visibilitychange", onVisibilityChanged);
}

function isDocumentVisible(): boolean {
	return document.visibilityState === "visible";
}

// 保存中（markSaving）と取得中（markOpening）の ID の集まりを、元の集まりを変えずに作り直す。
// 元を書き換えると、React が前と同じ値とみなして描き直さないため
function toReportIdsWith(
	reportIds: ReadonlySet<number>,
	reportId: number,
	isIncluded: boolean,
): ReadonlySet<number> {
	const nextIds = new Set(reportIds);
	if (isIncluded) {
		nextIds.add(reportId);
	} else {
		nextIds.delete(reportId);
	}
	return nextIds;
}

// 読み直した一覧のうち、保存中の行だけは今の一覧の行（プルダウンなどは先に書き換えた値、備考は保存前の値）を残す。
// 保存の前に DB を読んだ一覧が保存の応答より先に届いたとき、保存が終わるまでの間、行が一瞬古い値に戻って見えるのを防ぐため。
// 逆に、保存の応答より後に届く場合は、保存が終わった時点で読み直しをやり直して防ぐ（saveReportChanges）。
// 今の一覧にその行が無い（条件を変えた直後など）ときは、読み直した行を使う
function keepReportsBeingSaved(
	fetchedReports: ReportResponse[],
	current: ReportsState,
	savingReportIds: ReadonlySet<number>,
): ReportResponse[] {
	if (current.status !== "loaded" || savingReportIds.size === 0) {
		return fetchedReports;
	}
	return fetchedReports.map((fetchedReport) => {
		if (!savingReportIds.has(fetchedReport.id)) {
			return fetchedReport;
		}
		return (
			current.reports.find((report) => report.id === fetchedReport.id) ??
			fetchedReport
		);
	});
}

// サーバーが止まっているときなど、応答が届かないと fetch は状態コードの無い例外（TypeError）を投げる
function toSaveErrorMessage(error: unknown): string {
	if (error instanceof ApiResponseError) {
		return `保存できませんでした（${error.status}）。もう一度操作してください`;
	}
	return "保存できませんでした。通信を確かめてもう一度操作してください";
}

function toOpenErrorMessage(error: unknown, reportLabel: string): string {
	if (error instanceof ApiResponseError) {
		if (error.status === 404 && error.errorCode === fileNotFoundErrorCode) {
			return `「${reportLabel}」のファイルが見つかりません。同じ報告書をもう一度上げて置き換えてください`;
		}
		if (error.status === 404) {
			return "この報告書はすでに削除されていました";
		}
		return `ファイルを開けませんでした（${error.status}）。もう一度操作してください`;
	}
	return "ファイルを開けませんでした。通信を確かめてもう一度操作してください";
}

function toDeleteErrorMessage(error: unknown): string {
	if (error instanceof ApiResponseError) {
		if (error.status === 404) {
			return "この報告書はすでに削除されていました";
		}
		return `削除できませんでした（${error.status}）。もう一度操作してください`;
	}
	return "削除できませんでした。通信を確かめてもう一度操作してください";
}

// 見えないリンクを作って押させ、ブラウザに保存させる。
// URL をすぐに解放しないのは、click() の直後に解放すると保存が始まらないブラウザがあると言われるため（不確か。計画の U-04）。
// 待つ長さは、ブラウザに保存させるライブラリの FileSaver.js が使っている 40 秒に合わせた。その間はファイル1つ分のメモリを使う
function saveBlobAsFile(blob: Blob, fileName: string) {
	const url = URL.createObjectURL(blob);
	const link = document.createElement("a");
	link.href = url;
	link.download = fileName;
	link.click();
	setTimeout(() => URL.revokeObjectURL(url), objectUrlRevokeDelayMilliseconds);
}
