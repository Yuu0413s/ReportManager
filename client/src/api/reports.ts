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

// サーバーの ReportManager.Api/Reports/ReportUploadResponse.cs の enum と同じ値
export type ReportUploadStatus = "Registered" | "Duplicate" | "Invalid";

// サーバーの ReportManager.Api/Reports/FileNameParser.cs の FileNameError と同じ値
export type FileNameError =
	| "InvalidExtension"
	| "InvalidPrefix"
	| "InvalidDateFormat"
	| "NonexistentDate"
	| "InvalidSequenceNumber"
	| "EmptyFacilityName"
	| "InvalidFacilityNameCharacter";

// サーバーの ReportManager.Api/Reports/ReportUploadResponse.cs と同じ形。
// 送ったファイルとの組み合わせは配列の位置で決める（fileName は表示に使うだけ）
export type ReportUploadResponse = {
	fileName: string;
	status: ReportUploadStatus;
	// Registered: 新しい報告書の ID / Duplicate: すでにある報告書の ID / Invalid: null
	reportId: number | null;
	// Invalid のときだけ理由が入る
	error: FileNameError | null;
};

// 状態コードを持たせるのは、画面が 413（大きすぎる）とそれ以外で、利用者に伝えることを変えるため
export class ApiResponseError extends Error {
	readonly status: number;

	constructor(message: string, status: number) {
		super(message);
		this.name = "ApiResponseError";
		this.status = status;
	}
}

// Content-Type を自分で付けないのは、multipart の境界の文字列をブラウザに付けさせるため
export async function uploadReports(
	files: File[],
): Promise<ReportUploadResponse[]> {
	const formData = new FormData();
	for (const file of files) {
		formData.append("files", file);
	}

	const response = await fetch("/api/reports", {
		method: "POST",
		body: formData,
	});
	if (!response.ok) {
		const message =
			response.status === 413
				? `ファイルが大きすぎます（${response.status}）`
				: `上げられませんでした（${response.status}）`;
		throw new ApiResponseError(message, response.status);
	}
	return response.json();
}

export async function replaceReportFile(
	reportId: number,
	file: File,
): Promise<ReportResponse> {
	const formData = new FormData();
	formData.append("file", file);

	const response = await fetch(`/api/reports/${reportId}/file`, {
		method: "PUT",
		body: formData,
	});
	if (!response.ok) {
		throw new ApiResponseError(
			`置き換えられませんでした（${response.status}）`,
			response.status,
		);
	}
	return response.json();
}
