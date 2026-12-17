import { useEffect, useRef, useState } from "react";
import {
	ApiResponseError,
	fetchFacilities,
	fetchReports,
	type ReportResponse,
	type ReportSortOrder,
	type ReportUpdateRequest,
	updateReport,
} from "./api/reports.ts";
import { ReportFilters } from "./components/ReportFilters.tsx";
import { ReportTable } from "./components/ReportTable.tsx";
import { ReportUploadPanel } from "./components/ReportUploadPanel.tsx";

type ReportsState =
	| { status: "loading" }
	| { status: "failed" }
	| { status: "loaded"; reports: ReportResponse[] };

const loadingState: ReportsState = { status: "loading" };

export type SaveOptions = {
	// true: 送った値で先に行を書き換えてから保存する（プルダウン・チェックボックス・金額）。
	// false: 返った1件が届くまで行を変えない（備考。ポップアップが閉じるまで一覧に出さない）
	isOptimistic: boolean;
};

export default function App() {
	const [facility, setFacility] = useState<string | null>(null);
	const [sort, setSort] = useState<ReportSortOrder>("newest");
	const [reportsState, setReportsState] = useState<ReportsState>(loadingState);
	const [facilities, setFacilities] = useState<string[]>([]);
	const [isFacilitiesFailed, setIsFacilitiesFailed] = useState(false);
	// 報告書を上げた・置き換えたときに 1 増やし、一覧と施設名の一覧を読み直させる
	const [reloadKey, setReloadKey] = useState(0);
	// 保存が終わるまで、その行の入力を押せなくする。続けて2つ変えたとき、前の保存の失敗で元に戻すと、あとの変更まで消えるため
	const [savingReportIds, setSavingReportIds] = useState<ReadonlySet<number>>(
		new Set(),
	);
	// 一覧を読む effect は savingReportIds を依存に入れず（保存のたびに読み直さないため）、ここから今の値を読む
	const savingReportIdsRef = useRef<ReadonlySet<number>>(savingReportIds);
	const [saveErrorMessage, setSaveErrorMessage] = useState<string | null>(null);

	// 施設や並び順を変えても施設名の一覧は変わらないので、読み直すのは報告書を上げた・置き換えたときだけ。
	// 消したあと（#6）と、一覧の自動更新のとき（#7）に取り直す処理は、それぞれの Issue で作る
	// biome-ignore lint/correctness/useExhaustiveDependencies: reloadKey は中で使わないが、変わったときに読み直すために入れている
	useEffect(() => {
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
	}, [reloadKey]);

	// 後片付けで止めるのは、プルダウンを続けて変えたとき、前の条件の応答があとから届いて
	// 一覧を上書きし、プルダウンと一覧が食い違うのを防ぐため。
	// reloadKey で読み直すときは、条件が同じなので前の一覧を出したままにする（読み込み中…に戻すと表が消えて位置がずれる）
	// biome-ignore lint/correctness/useExhaustiveDependencies: reloadKey は中で使わないが、変わったときに読み直すために入れている
	useEffect(() => {
		const controller = new AbortController();
		fetchReports({ facility, sort, signal: controller.signal })
			.then((reports) =>
				setReportsState((current) => ({
					status: "loaded",
					reports: keepSavingReports(
						reports,
						current,
						savingReportIdsRef.current,
					),
				})),
			)
			.catch(() => {
				// abort() で止めた読み込みは、条件が変わっただけなので失敗にしない
				if (!controller.signal.aborted) {
					setReportsState({ status: "failed" });
				}
			});
		return () => controller.abort();
	}, [facility, sort, reloadKey]);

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
		const nextIds = new Set(savingReportIdsRef.current);
		if (isSaving) {
			nextIds.add(reportId);
		} else {
			nextIds.delete(reportId);
		}
		savingReportIdsRef.current = nextIds;
		setSavingReportIds(nextIds);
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

	// 失敗したら、もう一度一覧を取り直さずに、保存を始める前の行に戻す。
	// 取り直すと、もう1人の変更まで混ざり、どれが元に戻ったのか分かりにくいため
	async function saveReportChanges(
		report: ReportResponse,
		changes: ReportUpdateRequest,
		options: SaveOptions,
	): Promise<boolean> {
		setSaveErrorMessage(null);
		markSaving(report.id, true);
		if (options.isOptimistic) {
			replaceReport({ ...report, ...changes });
		}
		try {
			replaceReport(await updateReport(report.id, changes));
			return true;
		} catch (error) {
			replaceReport(report);
			setSaveErrorMessage(toSaveErrorMessage(error));
			return false;
		} finally {
			markSaving(report.id, false);
		}
	}

	function reportInvalidAmount() {
		setSaveErrorMessage("金額は0以上の整数で入れてください");
	}

	return (
		<main className="report-page">
			<h1 className="report-page__heading">作業報告書の管理</h1>
			<ReportUploadPanel onReportsChanged={reloadReportsAndFacilities} />
			<ReportFilters
				facilities={facilities}
				facility={facility}
				sort={sort}
				onFacilityChanged={selectFacility}
				onSortChanged={selectSort}
			/>
			{saveErrorMessage !== null && (
				<p className="report-save-error" role="alert">
					{saveErrorMessage}
				</p>
			)}
			<ReportsContent
				reportsState={reportsState}
				isFacilitiesFailed={isFacilitiesFailed}
				savingReportIds={savingReportIds}
				onReportChangesRequested={saveReportChanges}
				onInvalidAmountEntered={reportInvalidAmount}
			/>
		</main>
	);
}

function ReportsContent({
	reportsState,
	isFacilitiesFailed,
	savingReportIds,
	onReportChangesRequested,
	onInvalidAmountEntered,
}: {
	reportsState: ReportsState;
	isFacilitiesFailed: boolean;
	savingReportIds: ReadonlySet<number>;
	onReportChangesRequested: (
		report: ReportResponse,
		changes: ReportUpdateRequest,
		options: SaveOptions,
	) => Promise<boolean>;
	onInvalidAmountEntered: () => void;
}) {
	// 施設名の一覧の失敗も、一覧の失敗と同じ場所・同じ文言で出す。
	// 出さないと、プルダウンが「すべて」だけになり、絞り込めない理由が分からない
	if (isFacilitiesFailed || reportsState.status === "failed") {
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
			onReportChangesRequested={onReportChangesRequested}
			onInvalidAmountEntered={onInvalidAmountEntered}
		/>
	);
}

// 読み直した一覧のうち、保存中の行だけは今の一覧の行を残す。
// アップロードのあとの読み直しは一覧を「読み込み中」に戻さずに全体を置き換えるので、保存の前に DB を読んだ GET の応答が
// PATCH の応答よりあとに届くと、サーバーには新しい値があるのに、画面だけがエラーも無く元の値に戻るため。
// 今の一覧にその行が無い（条件を変えた直後など）ときは、読み直した行を使う
function keepSavingReports(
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
