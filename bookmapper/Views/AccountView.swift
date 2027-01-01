import SwiftUI

/// Sign in, sign up, and see how syncing is going.
struct AccountView: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(AccountStore.self) private var account
    @Environment(SyncService.self) private var sync

    var body: some View {
        NavigationStack {
            Group {
                if !account.isAvailable {
                    ContentUnavailableView(
                        "Sync Isn't Set Up",
                        systemImage: "icloud.slash",
                        description: Text("This build has no BookMapper server configured. Your catalog stays on this device.")
                    )
                } else if account.isSignedIn {
                    SignedInForm()
                } else {
                    SignInForm()
                }
            }
            .navigationTitle("Account & Sync")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("Done") { dismiss() }
                }
            }
        }
    }
}

private struct SignInForm: View {
    @Environment(AccountStore.self) private var account
    @Environment(SyncService.self) private var sync

    enum Mode: String, CaseIterable, Identifiable {
        case signIn = "Sign In", register = "Create Account"
        var id: Self { self }
    }

    @State private var mode: Mode = .signIn
    @State private var email = ""
    @State private var password = ""
    @State private var inviteCode = ""
    @State private var busy = false
    @State private var error: String?
    @FocusState private var focused: Field?

    enum Field { case email, password, inviteCode }

    private var canSubmit: Bool {
        guard !busy, email.contains("@") else { return false }
        return mode == .register
            ? password.count >= 8 && !inviteCode.trimmingCharacters(in: .whitespaces).isEmpty
            : !password.isEmpty
    }

    var body: some View {
        Form {
            Section {
                Label {
                    Text("Back up your catalog and keep it in step across your iPhone and the web. You can keep using BookMapper without an account.")
                } icon: {
                    Image(systemName: "arrow.triangle.2.circlepath.icloud")
                        .foregroundStyle(.tint)
                }
                .font(.subheadline)
            }

            if let notice = account.notice {
                Section {
                    Label(notice, systemImage: "exclamationmark.triangle")
                        .foregroundStyle(.orange)
                }
            }

            Section {
                Picker("Mode", selection: $mode) {
                    ForEach(Mode.allCases) { Text($0.rawValue).tag($0) }
                }
                .pickerStyle(.segmented)
                .listRowBackground(Color.clear)
                .listRowInsets(EdgeInsets())
            }

            Section {
                TextField("Email", text: $email)
                    .textContentType(.username)
                    .keyboardType(.emailAddress)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    .focused($focused, equals: .email)
                    .submitLabel(.next)
                    .onSubmit { focused = .password }
                SecureField("Password", text: $password)
                    .textContentType(mode == .register ? .newPassword : .password)
                    .focused($focused, equals: .password)
                    .submitLabel(mode == .register ? .next : .go)
                    .onSubmit {
                        if mode == .register { focused = .inviteCode } else if canSubmit { submit() }
                    }
                if mode == .register {
                    TextField("Invite Code", text: $inviteCode)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        .focused($focused, equals: .inviteCode)
                        .submitLabel(.go)
                        .onSubmit { if canSubmit { submit() } }
                }
            } footer: {
                if mode == .register {
                    Text("Passwords need at least 8 characters, with a number and a lowercase letter. BookMapper is a demo, so new accounts need an invite code. Your books on this iPhone will be uploaded to the new account.")
                }
            }

            if let error {
                Section {
                    Text(error).foregroundStyle(.red)
                }
            }

            Section {
                Button {
                    submit()
                } label: {
                    HStack {
                        Spacer()
                        if busy { ProgressView() } else { Text(mode.rawValue).bold() }
                        Spacer()
                    }
                }
                .disabled(!canSubmit)
            }
        }
        .onChange(of: mode) { error = nil }
    }

    private func submit() {
        busy = true
        error = nil
        Task {
            do {
                switch mode {
                case .signIn: try await account.signIn(email: email, password: password)
                case .register: try await account.register(email: email, password: password, inviteCode: inviteCode)
                }
                password = ""
                await sync.syncNow()
            } catch {
                self.error = error.localizedDescription
            }
            busy = false
        }
    }
}

private struct SignedInForm: View {
    @Environment(AccountStore.self) private var account
    @Environment(SyncService.self) private var sync

    @State private var confirmingSignOut = false
    @State private var confirmingDelete = false
    @State private var deleting = false
    @State private var deleteError: String?

    var body: some View {
        Form {
            Section("Signed In As") {
                Text(account.email ?? "")
            }

            Section {
                SyncStatusRow()
                Button {
                    Task { await sync.syncNow() }
                } label: {
                    Label("Sync Now", systemImage: "arrow.triangle.2.circlepath")
                }
                .disabled(sync.status == .syncing)
            } header: {
                Text("Sync")
            } footer: {
                Text("BookMapper syncs when it opens and a moment after you add, edit or delete a book. If the same book is edited in two places, the newest edit wins.")
            }

            if !sync.problems.isEmpty {
                Section {
                    ForEach(sync.problems, id: \.self) { Text($0).font(.subheadline) }
                } header: {
                    Text("Not Synced")
                } footer: {
                    Text("Edit these books to fix them and they'll sync next time.")
                }
            }

            if let web = APIClient.webURL {
                Section {
                    Link(destination: web) {
                        Label("Open BookMapper on the Web", systemImage: "safari")
                    }
                } footer: {
                    Text("Manage your library on a computer and share a public shelf.")
                }
            }

            Section {
                Button("Sign Out") { confirmingSignOut = true }
                Button("Delete Account…", role: .destructive) { confirmingDelete = true }
                    .disabled(deleting)
            } footer: {
                if let deleteError {
                    Text(deleteError).foregroundStyle(.red)
                }
            }
        }
        .confirmationDialog("Sign out?", isPresented: $confirmingSignOut, titleVisibility: .visible) {
            Button("Sign Out", role: .destructive) { account.signOut() }
        } message: {
            Text("Your books stay on this iPhone. They'll sync again when you sign back in.")
        }
        .confirmationDialog("Delete your account?", isPresented: $confirmingDelete, titleVisibility: .visible) {
            Button("Delete Account", role: .destructive) { deleteAccount() }
        } message: {
            Text("This permanently deletes your account and every book stored online, including on the web. Books on this iPhone are kept. This can't be undone.")
        }
    }

    private func deleteAccount() {
        deleting = true
        deleteError = nil
        Task {
            do {
                try await account.deleteAccount()
            } catch {
                deleteError = error.localizedDescription
            }
            deleting = false
        }
    }
}

/// "Synced 2 minutes ago", "Syncing…", or the last error. Also used under the catalog.
struct SyncStatusRow: View {
    @Environment(SyncService.self) private var sync

    var body: some View {
        switch sync.status {
        case .syncing:
            Label("Syncing…", systemImage: "arrow.triangle.2.circlepath")
        case .failed(let message):
            Label(message, systemImage: "exclamationmark.icloud")
                .foregroundStyle(.orange)
        case .idle:
            if let last = sync.lastSyncedAt {
                Label {
                    Text("Synced \(last, format: .relative(presentation: .named))")
                } icon: {
                    Image(systemName: "checkmark.icloud")
                }
            } else {
                Label("Not synced yet", systemImage: "icloud")
            }
        }
    }
}
