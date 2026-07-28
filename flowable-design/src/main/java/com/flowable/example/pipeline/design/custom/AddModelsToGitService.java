package com.flowable.example.pipeline.design.custom;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;

import org.apache.commons.io.FileUtils;
import org.eclipse.jgit.api.Git;
import org.eclipse.jgit.api.errors.GitAPIException;
import org.flowable.http.common.api.HttpRequest;
import org.flowable.http.common.api.HttpResponse;
import org.flowable.http.common.api.client.FlowableHttpClient;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.stereotype.Service;
import org.springframework.util.FileSystemUtils;

import com.fasterxml.jackson.databind.JsonNode;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.node.ArrayNode;
import com.flowable.design.engine.DesignEngineConfiguration;
import com.flowable.design.engine.api.history.PackageRevision;

/**
 * Downloads a Design app revision's exported models into model-repository/runtime and any
 * in-flight test models into model-repository/tests, then commits both into the standalone git
 * repository at model-repository/. Triggered by CustomAppPublishListener on every new revision.
 */
@Service
public class AddModelsToGitService {

    private static final Logger LOGGER = LoggerFactory.getLogger(AddModelsToGitService.class);

    private final String repositoryPath;
    private final FlowableHttpClient httpClientWork;
    private final ObjectMapper objectMapper;
    private final String flowableWorkUri;

    public AddModelsToGitService(DesignEngineConfiguration engineConfiguration,
            @Value("${flowable.design.remote.idm-url}") String flowableWorkUri,
            @Value("${deployment.model-repository-path:../model-repository/}") String repositoryPath) {
        this.httpClientWork = engineConfiguration.getRemoteFlowableHttpClient();
        // Built locally rather than injected: Flowable's own ObjectMapper bean wiring has
        // changed across versions before, and this class only needs plain JSON read/pretty-print.
        this.objectMapper = new ObjectMapper();
        this.flowableWorkUri = flowableWorkUri;
        this.repositoryPath = repositoryPath;
    }

    public void addZipToGitRepository(PackageRevision packageRevision, byte[] exportBytes) throws IOException, GitAPIException {
        File repository = new File(repositoryPath);
        File appDirectory = new File(repository.getAbsolutePath());
        cleanupOldAppFiles(
                new File(appDirectory, "runtime"),
                new File(appDirectory, "tests")
        );
        String appKey = packageRevision.getPackageKey();
        downloadModelZip(new File(appDirectory, "runtime"), exportBytes);
        downloadTestsFromWork(new File(appDirectory, "tests"));
        addFilesToGitRepository(repository, ".", appKey, packageRevision);
    }

    private void downloadModelZip(File appDirectory, byte[] content) throws IOException {
        ZipInputStream zipInputStream = new ZipInputStream(new ByteArrayInputStream(content));
        ZipEntry zipEntry = zipInputStream.getNextEntry();
        byte[] buffer = new byte[1024];
        while (zipEntry != null) {
            // Design's export bundle includes an internal variable-lineage cache file
            // (<revisionKey>.dataModel) alongside the real models; it isn't a model and
            // shouldn't be tracked in the runtime directory.
            if (zipEntry.getName().endsWith(".dataModel")) {
                zipEntry = zipInputStream.getNextEntry();
                continue;
            }
            File newFile = newFile(appDirectory, zipEntry);
            if (zipEntry.isDirectory()) {
                if (!newFile.isDirectory() && !newFile.mkdirs()) {
                    throw new IOException("Failed to create directory " + newFile);
                }
            } else {
                File parent = newFile.getParentFile();
                if (!parent.isDirectory() && !parent.mkdirs()) {
                    throw new IOException("Failed to create directory " + parent);
                }

                // write file content
                FileOutputStream fileOutputStream = new FileOutputStream(newFile);
                int len;
                while ((len = zipInputStream.read(buffer)) > 0) {
                    fileOutputStream.write(buffer, 0, len);
                }
                fileOutputStream.close();
            }
            zipEntry = zipInputStream.getNextEntry();
        }
        zipInputStream.closeEntry();
        zipInputStream.close();
    }

    private void downloadTestsFromWork(File tests) throws IOException {
        // TODO restrict to app context by calling it for each bpmn/cmmn: ?scopeDefinitionKey=thisIsMyTestApp&scopeType=bpmn
        HttpRequest httpGet = new HttpRequest();
        httpGet.setMethod("GET");
        httpGet.setUrl(flowableWorkUri + "/inspect-api/inflight-test-models");
        HttpResponse httpResponse = this.httpClientWork.prepareRequest(httpGet).call();
        if (httpResponse.getStatusCode() != 200) {
            LOGGER.warn("Skipping inspect test download: /inspect-api/inflight-test-models returned HTTP {}", httpResponse.getStatusCode());
            return;
        }
        ArrayNode availableTests = this.objectMapper.readValue(httpResponse.getBody(), ArrayNode.class);
        for (JsonNode availableTest : availableTests) {
            String testId = availableTest.get("id").asText();

            HttpRequest testModel = new HttpRequest();
            testModel.setMethod("GET");
            testModel.setUrl(flowableWorkUri + "/inspect-api/inflight-test-models/" + testId + "/json");
            HttpResponse testHttpResponse = this.httpClientWork.prepareRequest(testModel).call();
            if (testHttpResponse.getStatusCode() != 200) {
                LOGGER.warn("Skipping test model {}: returned HTTP {}", testId, testHttpResponse.getStatusCode());
                continue;
            }
            ByteArrayInputStream prettyJsonStream = prettifyJson(testHttpResponse);
            FileUtils.copyInputStreamToFile(prettyJsonStream, new File(tests, testId + ".json"));
        }
    }

    private void cleanupOldAppFiles(File... appDirectories) {
        for (File appDirectory : appDirectories) {
            LOGGER.warn("Removing app directory {}", appDirectory);
            FileSystemUtils.deleteRecursively(appDirectory);
        }
    }

    private void addFilesToGitRepository(File repository, String appDirectory, String appKey, PackageRevision revision) throws IOException, GitAPIException {
        // TODO: determine GIT repository based on app package
        Git modelRepositoryGit = Git.open(repository);
        // TODO: run git update to ensure it's up to date
        modelRepositoryGit.add()
                .setUpdate(true)
                .addFilepattern(appDirectory)
                .call();
        modelRepositoryGit.add()
                .addFilepattern(appDirectory)
                .call();

        modelRepositoryGit.commit()
                .setAuthor(revision.getCreatedBy(), revision.getCreatedBy() + "@example.com")
                .setMessage("Updated revision '" + revision.getKey() + "' for app '" + appKey + "' ")
                .call();

        // TODO: push, once the standalone model-repository has a configured remote
        //modelRepositoryGit.push().call();
    }

    public static File newFile(File destinationDir, ZipEntry zipEntry) throws IOException {
        File destFile = new File(destinationDir, zipEntry.getName());

        String destDirPath = destinationDir.getCanonicalPath();
        String destFilePath = destFile.getCanonicalPath();

        if (!destFilePath.startsWith(destDirPath + File.separator)) {
            throw new IOException("Entry is outside of the target dir: " + zipEntry.getName());
        }

        return destFile;
    }

    private ByteArrayInputStream prettifyJson(HttpResponse testHttpResponse) throws IOException {
        JsonNode jsonNode = this.objectMapper.readValue(testHttpResponse.getBody(), JsonNode.class);
        String prettyJson = this.objectMapper.writerWithDefaultPrettyPrinter().writeValueAsString(jsonNode);
        return new ByteArrayInputStream(prettyJson.getBytes(StandardCharsets.UTF_8));
    }
}
