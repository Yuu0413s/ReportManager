// サーバーの ReportManager.Api/Reports/Report.cs の enum と同じ値
export type BillingInstruction =
	"NoBilling" | "WithEstimate" | "WithoutEstimate";

// サーバーの ReportManager.Api/Reports/ReportEndpoints.cs が受け付ける sort の値
export type ReportSortOrder = "newest" | "oldest";

// サーバーの ReportManager.Api/Reports/ReportResponse.cs と同じ形
export type ReportResponse = {
	id: number;
	facilityName: string;
	// "2026-12-16" の形
	workDate: string;
	// 0 は連番なし
	sequenceNumber: number;
	billingInstruction: BillingInstruction | null;
	note: string | null;
	amount: number | null;
	isUrgent: boolean;
	isBilled: boolean;
};

export async function fetchReports(options: {
	facility: string | null;
	sort: ReportSortOrder;
	signal?: AbortSignal;
}): Promise<ReportResponse[]> {
	const searchParameters = new URLSearchParams({ sort: options.sort });
	if (options.facility !== null) {
		searchParameters.set("facility", options.facility);
	}

	const response = await fetch(`/api/reports?${searchParameters}`, {
		signal: options.signal,
	});
	if (!response.ok) {
		throw new Error(`報告書の一覧を読み込めませんでした（${response.status}）`);
	}
	return response.json();
}

export async function fetchFacilities(signal?: AbortSignal): Promise<string[]> {
	const response = await fetch("/api/facilities", { signal });
	if (!response.ok) {
		throw new Error(`施設名の一覧を読み込めませんでした（${response.status}）`);
	}
	return response.json();
}
