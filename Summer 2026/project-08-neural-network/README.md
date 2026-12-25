# Neural Network from Scratch

A feedforward neural network implemented using only Python and NumPy — no PyTorch, no TensorFlow, no Keras.

## Results

| Dataset | Accuracy |
|---------|----------|
| MNIST (handwritten digits) | **98.0%** |

The saved weights get 9,801 of the 10,000 test images right. Training again with the code as it is now gives 98.28%, see `training-log.txt`.

## Running it

```bash
pip install numpy matplotlib pillow flask scikit-learn

# Train on MNIST — downloads automatically on first run (~11 MB)
python train_mnist.py

# Run the web interface
cd webapp && python app.py
# Open http://localhost:5000
```

## Tests

```bash
python -m unittest discover tests
```

The most important one compares the gradients from backpropagation with gradients measured the slow way: change one weight a tiny bit and see how much the loss moves. It found a real mistake. The gradient was divided by the batch size twice, once in the loss and once in the layer, so every step was too small. Adam hides that because it scales the steps itself, plain gradient descent doesn't.

## Architecture

```
Input (784) → Dense 256 ReLU → Dense 128 ReLU → Output 10 Softmax
```

| File | Description |
|------|-------------|
| `neuralnet/layer.py` | Fully-connected layer with forward/backward passes |
| `neuralnet/activations.py` | ReLU, sigmoid, softmax and their derivatives |
| `neuralnet/loss.py` | Categorical cross-entropy + gradient |
| `neuralnet/network.py` | Assembles layers, runs training loop with mini-batch SGD |
| `train_mnist.py` | Training script for MNIST |
| `webapp/app.py` | Flask backend: accepts canvas image, returns prediction |
| `webapp/static/index.html` | Frontend: canvas drawing + probability display |

## How backpropagation actually works (plain language)

A neural network is a function with millions of parameters (weights). Training means finding
parameter values that minimize the loss (error) on the training data.

**Forward pass:** Input flows through each layer, producing an output (the prediction).

**Loss:** We measure how wrong the prediction is. For multi-class classification, I use
categorical cross-entropy: `-sum(true_label * log(predicted_prob))`.

**Backward pass (backpropagation):** To minimize the loss, we need to know how much each
weight contributes to the error. The chain rule from calculus lets us compute this.

Starting from the output layer and working backwards:
- At the output layer, the gradient of `cross_entropy(softmax(z))` simplifies to
  `predictions - true_labels` (I derived this by hand; it's a beautiful simplification).
- At each hidden layer, we multiply the incoming gradient by the layer's activation derivative
  to get the gradient for that layer's weights.
- We then use these gradients to update the weights: `W = W - lr * dL/dW`.

**Why mini-batches:** Processing one sample at a time (`batch_size=1`) gives noisy gradient
estimates. Processing the full dataset at once is accurate but slow. Mini-batches (32-256
samples) are a sweet spot that's fast and has enough variance to escape local minima.

**Why weight initialization matters:** If all weights start at zero, every neuron in a layer
computes the same output and receives the same gradient, so the network can't differentiate
between neurons. I use He initialization (`W ~ N(0, sqrt(2/n))`) which is designed for ReLU
layers and keeps gradient magnitudes stable during early training.
