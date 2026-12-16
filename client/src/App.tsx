import { useEffect, useState } from "react";
import {
	fetchFacilities,
	fetchReports,
	type ReportResponse,
	type ReportSortOrder,
} from "./api/reports.ts";
import { ReportFilters } from "./components/ReportFilters.tsx";
import { ReportTable } from "./components/ReportTable.tsx";

type ReportsState =
	| { status: "loading" }
	| { status: "failed" }
	| { status: "loaded"; reports: ReportResponse[] };

const loadingState: ReportsState = { status: "loading" };

export default function App() {
	const [facility, setFacility] = useState<string | null>(null);
	const [sort, setSort] = useState<ReportSortOrder>("newest");
	const [reportsState, setReportsState] = useState<ReportsState>(loadingState);
	const [facilities, setFacilities] = useState<string[]>([]);
	const [isFacilitiesFailed, setIsFacilitiesFailed] = useState(false);

	// 施設や並び順を変えても施設名の一覧は変わらないので、読み直さない。
	// 報告書を上げた・消したあと（#4・#6）と、一覧の自動更新のとき（#7）に取り直す処理は、それぞれの Issue で作る
	useEffect(() => {
		const controller = new AbortController();
		fetchFacilities(controller.signal)
			.then(setFacilities)
			.catch(() => {
				if (!controller.signal.aborted) {
					setIsFacilitiesFailed(true);
				}
			});
		return () => controller.abort();
	}, []);

	// 後片付けで止めるのは、プルダウンを続けて変えたとき、前の条件の応答があとから届いて
	// 一覧を上書きし、プルダウンと一覧が食い違うのを防ぐため
	useEffect(() => {
		const controller = new AbortController();
		fetchReports({ facility, sort, signal: controller.signal })
			.then((reports) => setReportsState({ status: "loaded", reports }))
			.catch(() => {
				// abort() で止めた読み込みは、条件が変わっただけなので失敗にしない
				if (!controller.signal.aborted) {
					setReportsState({ status: "failed" });
				}
			});
		return () => controller.abort();
	}, [facility, sort]);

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

	return (
		<main className="report-page">
			<h1 className="report-page__heading">作業報告書の管理</h1>
			<ReportFilters
				facilities={facilities}
				facility={facility}
				sort={sort}
				onFacilityChanged={selectFacility}
				onSortChanged={selectSort}
			/>
			<ReportsContent
				reportsState={reportsState}
				isFacilitiesFailed={isFacilitiesFailed}
			/>
		</main>
	);
}

function ReportsContent({
	reportsState,
	isFacilitiesFailed,
}: {
	reportsState: ReportsState;
	isFacilitiesFailed: boolean;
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
	return <ReportTable reports={reportsState.reports} />;
}
